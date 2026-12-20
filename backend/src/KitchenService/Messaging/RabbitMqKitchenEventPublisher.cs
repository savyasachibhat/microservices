using System.Diagnostics;
using System.Text;
using System.Text.Json;
using KitchenService.Events;
using RabbitMQ.Client;

namespace KitchenService.Messaging;

public sealed class RabbitMqKitchenEventPublisher(
    IConfiguration configuration,
    ILogger<RabbitMqKitchenEventPublisher> logger) : IKitchenEventPublisher
{
    public const string ExchangeName = "tiffin.events";
    public const string StatusRoutingKey = "kitchen.status";

    private static readonly ActivitySource ActivitySource = new("KitchenService.Messaging");

    public async Task PublishStatusChangedAsync(KitchenStatusChangedEvent statusEvent, CancellationToken cancellationToken = default)
    {
        using var activity = ActivitySource.StartActivity("rabbitmq.publish kitchen.status", ActivityKind.Producer);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("order.id", statusEvent.OrderId);
        activity?.SetTag("correlation.id", statusEvent.CorrelationId);

        var amqpUri = configuration.GetConnectionString("RabbitMq") ?? "amqp://guest:guest@localhost:5672/";
        var factory = new ConnectionFactory { Uri = new Uri(amqpUri) };

        await using var connection = await factory.CreateConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            exchange: ExchangeName,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        var payload = JsonSerializer.SerializeToUtf8Bytes(statusEvent);
        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            CorrelationId = statusEvent.CorrelationId,
            Headers = new Dictionary<string, object?>
            {
                ["X-Correlation-Id"] = Encoding.UTF8.GetBytes(statusEvent.CorrelationId)
            }
        };

        var traceParent = Activity.Current?.Id;
        if (!string.IsNullOrWhiteSpace(traceParent))
        {
            properties.Headers["traceparent"] = Encoding.UTF8.GetBytes(traceParent);
        }

        await channel.BasicPublishAsync(
            exchange: ExchangeName,
            routingKey: StatusRoutingKey,
            mandatory: false,
            basicProperties: properties,
            body: payload,
            cancellationToken: cancellationToken);

        logger.LogInformation(
            "Published KitchenStatusChangedEvent for order {OrderId} -> {Status}",
            statusEvent.OrderId,
            statusEvent.NewStatus);
    }
}

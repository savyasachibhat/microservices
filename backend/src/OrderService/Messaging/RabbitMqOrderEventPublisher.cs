using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OrderService.Events;
using RabbitMQ.Client;

namespace OrderService.Messaging;

public sealed class RabbitMqOrderEventPublisher(
    IConfiguration configuration,
    ILogger<RabbitMqOrderEventPublisher> logger) : IOrderEventPublisher
{
    public const string ExchangeName = "tiffin.events";
    public const string OrderPlacedRoutingKey = "order.placed";

    private static readonly ActivitySource ActivitySource = new("OrderService.Messaging");

    public async Task PublishOrderPlacedAsync(OrderPlacedEvent orderPlacedEvent, CancellationToken cancellationToken = default)
    {
        using var activity = ActivitySource.StartActivity("rabbitmq.publish order.placed", ActivityKind.Producer);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.destination.name", ExchangeName);
        activity?.SetTag("messaging.routing_key", OrderPlacedRoutingKey);
        activity?.SetTag("order.id", orderPlacedEvent.OrderId);
        activity?.SetTag("correlation.id", orderPlacedEvent.CorrelationId);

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

        var payload = JsonSerializer.SerializeToUtf8Bytes(orderPlacedEvent);
        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            CorrelationId = orderPlacedEvent.CorrelationId,
            Headers = new Dictionary<string, object?>
            {
                ["X-Correlation-Id"] = Encoding.UTF8.GetBytes(orderPlacedEvent.CorrelationId)
            }
        };

        var traceParent = Activity.Current?.Id;
        if (!string.IsNullOrWhiteSpace(traceParent))
        {
            properties.Headers["traceparent"] = Encoding.UTF8.GetBytes(traceParent);
        }

        await channel.BasicPublishAsync(
            exchange: ExchangeName,
            routingKey: OrderPlacedRoutingKey,
            mandatory: false,
            basicProperties: properties,
            body: payload,
            cancellationToken: cancellationToken);

        logger.LogInformation(
            "Published OrderPlacedEvent for order {OrderId} to exchange {Exchange} ({RoutingKey})",
            orderPlacedEvent.OrderId,
            ExchangeName,
            OrderPlacedRoutingKey);
    }
}

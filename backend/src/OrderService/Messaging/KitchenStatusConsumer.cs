using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrderService.Data;
using OrderService.Events;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Serilog.Context;

namespace OrderService.Messaging;

// Listens for KitchenStatusChangedEvent messages published by KitchenService
// and updates the matching order's status in OrderService's own database.
public sealed class KitchenStatusConsumer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<KitchenStatusConsumer> logger) : BackgroundService
{
    public const string QueueName = "orders.kitchen-status";
    public const string RoutingKey = "kitchen.status";

    private static readonly ActivitySource ActivitySource = new("OrderService.Messaging");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var amqpUri = configuration.GetConnectionString("RabbitMq") ?? "amqp://guest:guest@localhost:5672/";

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var factory = new ConnectionFactory { Uri = new Uri(amqpUri) };
                await using var connection = await factory.CreateConnectionAsync(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await channel.ExchangeDeclareAsync(
                    exchange: RabbitMqOrderEventPublisher.ExchangeName,
                    type: ExchangeType.Topic,
                    durable: true,
                    autoDelete: false,
                    cancellationToken: stoppingToken);

                await channel.QueueDeclareAsync(
                    queue: QueueName,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    cancellationToken: stoppingToken);

                await channel.QueueBindAsync(
                    queue: QueueName,
                    exchange: RabbitMqOrderEventPublisher.ExchangeName,
                    routingKey: RoutingKey,
                    cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(ea, channel, stoppingToken);
                };

                await channel.BasicConsumeAsync(queue: QueueName, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);
                logger.LogInformation("KitchenStatusConsumer listening on queue {QueueName}", QueueName);

                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "KitchenStatusConsumer could not connect to RabbitMQ. Retrying in 5 seconds...");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task HandleMessageAsync(BasicDeliverEventArgs ea, IChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            var evt = JsonSerializer.Deserialize<KitchenStatusChangedEvent>(ea.Body.Span);
            if (evt is null)
            {
                await channel.BasicAckAsync(ea.DeliveryTag, false, cancellationToken);
                return;
            }

            var correlationId = ExtractHeader(ea.BasicProperties, "X-Correlation-Id") ?? evt.CorrelationId;
            var traceParent = ExtractHeader(ea.BasicProperties, "traceparent");

            ActivityContext parentContext = default;
            if (!string.IsNullOrWhiteSpace(traceParent))
            {
                ActivityContext.TryParse(traceParent, null, out parentContext);
            }

            using var activity = ActivitySource.StartActivity("rabbitmq.consume kitchen.status", ActivityKind.Consumer, parentContext);
            activity?.SetTag("order.id", evt.OrderId);
            activity?.SetTag("correlation.id", correlationId);

            using (LogContext.PushProperty("CorrelationId", correlationId))
            using (LogContext.PushProperty("TraceId", Activity.Current?.TraceId.ToString() ?? "none"))
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();

                var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == evt.OrderId, cancellationToken);
                if (order is not null)
                {
                    order.Status = evt.NewStatus;
                    order.UpdatedAtUtc = evt.UpdatedAtUtc;
                    await db.SaveChangesAsync(cancellationToken);

                    logger.LogInformation("Order {OrderId} status updated to {Status} from KitchenService event", order.Id, order.Status);
                }
                else
                {
                    logger.LogWarning("Received KitchenStatusChangedEvent for unknown order {OrderId}", evt.OrderId);
                }
            }

            await channel.BasicAckAsync(ea.DeliveryTag, false, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to process KitchenStatusChangedEvent");
            await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: false, cancellationToken: cancellationToken);
        }
    }

    private static string? ExtractHeader(IReadOnlyBasicProperties properties, string key)
    {
        if (properties.Headers is null || !properties.Headers.TryGetValue(key, out var raw) || raw is null)
        {
            return null;
        }

        return raw switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            string s => s,
            _ => raw.ToString()
        };
    }
}

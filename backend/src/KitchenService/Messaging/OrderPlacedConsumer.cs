using System.Diagnostics;
using System.Text;
using System.Text.Json;
using KitchenService.Data;
using KitchenService.Events;
using KitchenService.Models.Entities;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Serilog.Context;

namespace KitchenService.Messaging;

// Consumes OrderPlacedEvent from RabbitMQ and creates a kitchen ticket.
// Reads X-Correlation-Id and traceparent from the message headers so logs and traces
// stay linked across the async message boundary.
public sealed class OrderPlacedConsumer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<OrderPlacedConsumer> logger) : BackgroundService
{
    public const string QueueName = "kitchen.orders-placed";
    public const string RoutingKey = "order.placed";

    private static readonly ActivitySource ActivitySource = new("KitchenService.Messaging");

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
                    exchange: RabbitMqKitchenEventPublisher.ExchangeName,
                    type: ExchangeType.Topic,
                    durable: true,
                    autoDelete: false,
                    cancellationToken: stoppingToken);

                var deadLetterArgs = await RabbitMqRetryTopology.DeclareAsync(channel, stoppingToken);

                await channel.QueueDeclareAsync(
                    queue: QueueName,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: deadLetterArgs,
                    cancellationToken: stoppingToken);

                await channel.QueueBindAsync(
                    queue: QueueName,
                    exchange: RabbitMqKitchenEventPublisher.ExchangeName,
                    routingKey: RoutingKey,
                    cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(ea, channel, stoppingToken);
                };

                await channel.BasicConsumeAsync(queue: QueueName, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);
                logger.LogInformation("OrderPlacedConsumer listening on queue {QueueName}", QueueName);

                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "OrderPlacedConsumer could not connect to RabbitMQ. Retrying in 5 seconds...");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task HandleMessageAsync(BasicDeliverEventArgs ea, IChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            var evt = JsonSerializer.Deserialize<OrderPlacedEvent>(ea.Body.Span);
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

            using var activity = ActivitySource.StartActivity("rabbitmq.consume order.placed", ActivityKind.Consumer, parentContext);
            activity?.SetTag("order.id", evt.OrderId);
            activity?.SetTag("correlation.id", correlationId);

            using (LogContext.PushProperty("CorrelationId", correlationId))
            using (LogContext.PushProperty("TraceId", Activity.Current?.TraceId.ToString() ?? "none"))
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KitchenDbContext>();

                var exists = await db.KitchenTickets.AnyAsync(t => t.OrderId == evt.OrderId, cancellationToken);
                if (!exists)
                {
                    db.KitchenTickets.Add(new KitchenTicket
                    {
                        OrderId = evt.OrderId,
                        CustomerName = evt.CustomerName,
                        ItemName = evt.ItemName,
                        Quantity = evt.Quantity,
                        DeliveryNote = evt.DeliveryNote,
                        Status = TicketStatuses.Queued,
                        CorrelationId = correlationId,
                        ReceivedAtUtc = evt.PlacedAtUtc,
                        UpdatedAtUtc = DateTime.UtcNow
                    });
                    await db.SaveChangesAsync(cancellationToken);

                    logger.LogInformation(
                        "Created kitchen ticket for order {OrderId} ({Quantity}x {ItemName} for {CustomerName})",
                        evt.OrderId,
                        evt.Quantity,
                        evt.ItemName,
                        evt.CustomerName);
                }
                else
                {
                    logger.LogInformation("Duplicate OrderPlacedEvent ignored for order {OrderId}", evt.OrderId);
                }
            }

            await channel.BasicAckAsync(ea.DeliveryTag, false, cancellationToken);
        }
        catch (Exception ex)
        {
            var attempt = RabbitMqRetryTopology.GetRetryAttemptCount(ea.BasicProperties, QueueName) + 1;

            if (attempt > RabbitMqRetryTopology.MaxRetries)
            {
                logger.LogError(
                    ex,
                    "Failed to process OrderPlacedEvent after {Attempt} attempts - sending to dead-letter queue {DeadLetterQueue}",
                    attempt,
                    RabbitMqRetryTopology.DeadLetterQueueName);
                await RabbitMqRetryTopology.PublishToDeadLetterQueueAsync(channel, ea.Body, ea.BasicProperties, cancellationToken);
                await channel.BasicAckAsync(ea.DeliveryTag, false, cancellationToken);
            }
            else
            {
                logger.LogWarning(
                    ex,
                    "Failed to process OrderPlacedEvent (attempt {Attempt}/{MaxRetries}) - routing to retry queue for a delayed re-attempt",
                    attempt,
                    RabbitMqRetryTopology.MaxRetries);
                // requeue: false sends it to the main queue's dead-letter target (the retry
                // exchange/queue declared above), not back onto this same queue immediately.
                await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: false, cancellationToken: cancellationToken);
            }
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

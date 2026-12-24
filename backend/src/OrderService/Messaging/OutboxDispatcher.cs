using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrderService.Data;
using OrderService.Events;
using OrderService.Observability;

namespace OrderService.Messaging;

/// <summary>
/// Polls OutboxMessages for rows no one has published yet and publishes them. This is the
/// other half of the outbox pattern: OrdersController writes the Order and the OutboxMessage
/// in one atomic transaction (see OrderDbContext), so the row is guaranteed to exist even if
/// RabbitMQ was down at the moment the order was placed. This dispatcher's job is just to
/// notice it and keep retrying until it succeeds - unlike the RabbitMQ-side DLQ (which
/// protects against a *consumer* repeatedly failing to process a bad message), this is a
/// *producer*-side retry against a transient broker outage, so it retries indefinitely rather
/// than giving up after N attempts - there's no "poison payload" failure mode here, only
/// "RabbitMQ isn't reachable yet."
/// </summary>
public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    OrderMetrics metrics,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private const int BatchSize = 20;
    private const int AttemptsBeforeLoudLogging = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await DispatchPendingAsync(stoppingToken);
        }
    }

    private async Task DispatchPendingAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<IOrderEventPublisher>();

        var pending = await db.OutboxMessages
            .Where(m => m.PublishedAtUtc == null)
            .OrderBy(m => m.CreatedAtUtc)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        foreach (var message in pending)
        {
            try
            {
                switch (message.EventType)
                {
                    case nameof(OrderPlacedEvent):
                        var evt = JsonSerializer.Deserialize<OrderPlacedEvent>(message.Payload)
                            ?? throw new InvalidOperationException("Outbox payload deserialized to null.");
                        await publisher.PublishOrderPlacedAsync(evt, cancellationToken);
                        break;
                    default:
                        logger.LogError("Unknown outbox event type {EventType} for message {MessageId} - cannot dispatch", message.EventType, message.Id);
                        continue;
                }

                message.PublishedAtUtc = DateTime.UtcNow;
                metrics.RecordOutboxPublished();
                logger.LogInformation("Outbox message {MessageId} ({EventType}) published after {Attempts} attempt(s)", message.Id, message.EventType, message.Attempts + 1);
            }
            catch (Exception ex)
            {
                message.Attempts++;
                message.LastError = ex.Message;
                metrics.RecordOutboxPublishFailure();

                if (message.Attempts >= AttemptsBeforeLoudLogging)
                {
                    logger.LogError(ex, "Outbox message {MessageId} ({EventType}) has failed {Attempts} times - still retrying, but this needs attention", message.Id, message.EventType, message.Attempts);
                }
                else
                {
                    logger.LogWarning(ex, "Outbox message {MessageId} ({EventType}) failed to publish (attempt {Attempts}) - will retry", message.Id, message.EventType, message.Attempts);
                }
            }
        }

        if (pending.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

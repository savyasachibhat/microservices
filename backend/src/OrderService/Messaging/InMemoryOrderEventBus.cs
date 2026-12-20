using System.Collections.Concurrent;
using OrderService.Events;

namespace OrderService.Messaging;

// Used in automated tests (and optional no-broker dev mode) so tests never need live RabbitMQ.
public sealed class InMemoryOrderEventBus : IOrderEventPublisher
{
    public ConcurrentQueue<OrderPlacedEvent> PublishedOrders { get; } = new();

    public Task PublishOrderPlacedAsync(OrderPlacedEvent orderPlacedEvent, CancellationToken cancellationToken = default)
    {
        PublishedOrders.Enqueue(orderPlacedEvent);
        return Task.CompletedTask;
    }
}

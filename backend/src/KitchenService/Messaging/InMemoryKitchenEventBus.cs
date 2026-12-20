using System.Collections.Concurrent;
using KitchenService.Events;

namespace KitchenService.Messaging;

public sealed class InMemoryKitchenEventBus : IKitchenEventPublisher
{
    public ConcurrentQueue<KitchenStatusChangedEvent> PublishedUpdates { get; } = new();

    public Task PublishStatusChangedAsync(KitchenStatusChangedEvent statusEvent, CancellationToken cancellationToken = default)
    {
        PublishedUpdates.Enqueue(statusEvent);
        return Task.CompletedTask;
    }
}

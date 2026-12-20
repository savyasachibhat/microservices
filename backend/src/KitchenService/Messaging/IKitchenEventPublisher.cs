using KitchenService.Events;

namespace KitchenService.Messaging;

public interface IKitchenEventPublisher
{
    Task PublishStatusChangedAsync(KitchenStatusChangedEvent statusEvent, CancellationToken cancellationToken = default);
}

using OrderService.Events;

namespace OrderService.Messaging;

public interface IOrderEventPublisher
{
    Task PublishOrderPlacedAsync(OrderPlacedEvent orderPlacedEvent, CancellationToken cancellationToken = default);
}

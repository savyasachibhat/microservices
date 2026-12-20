namespace KitchenService.Events;

public record OrderPlacedEvent(
    int OrderId,
    string CustomerName,
    int MenuItemId,
    string ItemName,
    int Quantity,
    decimal TotalAmount,
    string? DeliveryNote,
    string CorrelationId,
    DateTime PlacedAtUtc);

public record KitchenStatusChangedEvent(
    int OrderId,
    string NewStatus,
    string CorrelationId,
    DateTime UpdatedAtUtc);

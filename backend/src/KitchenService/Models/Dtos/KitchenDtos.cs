namespace KitchenService.Models.Dtos;

public record KitchenTicketDto(
    int Id,
    int OrderId,
    string CustomerName,
    string ItemName,
    int Quantity,
    string? DeliveryNote,
    string Status,
    string CorrelationId,
    DateTime ReceivedAtUtc,
    DateTime UpdatedAtUtc,
    bool CanAdvance);

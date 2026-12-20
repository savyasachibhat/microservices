using System.ComponentModel.DataAnnotations;

namespace OrderService.Models.Dtos;

public record CreateOrderRequest(
    [Required, MaxLength(100)] string CustomerName,
    [Range(1, int.MaxValue)] int MenuItemId,
    [Range(1, 20)] int Quantity,
    [MaxLength(200)] string? DeliveryNote);

public record MenuItemSnapshot(
    int Id,
    string Name,
    decimal Price,
    bool IsAvailable);

public record OrderDto(
    int Id,
    string CustomerName,
    int MenuItemId,
    string ItemName,
    decimal UnitPrice,
    int Quantity,
    decimal TotalAmount,
    string? DeliveryNote,
    string Status,
    string CorrelationId,
    string TraceId,
    DateTime PlacedAtUtc,
    DateTime UpdatedAtUtc);

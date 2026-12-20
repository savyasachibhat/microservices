namespace KitchenService.Models.Entities;

public static class TicketStatuses
{
    public const string Queued = "Queued";
    public const string Preparing = "Preparing";
    public const string Ready = "Ready";
    public const string Delivered = "Delivered";

    public static string? Next(string current) => current switch
    {
        Queued => Preparing,
        Preparing => Ready,
        Ready => Delivered,
        _ => null
    };
}

public class KitchenTicket
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public string? DeliveryNote { get; set; }
    public string Status { get; set; } = TicketStatuses.Queued;
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

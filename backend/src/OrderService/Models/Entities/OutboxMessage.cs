namespace OrderService.Models.Entities;

/// <summary>
/// The outbox pattern: instead of (1) saving the order, then (2) separately publishing an
/// event to RabbitMQ - two independent operations where step 2 can fail after step 1 already
/// committed (a dual-write problem, found live in this project's audit: a RabbitMQ outage at
/// the moment of publish meant the order was saved but the kitchen never heard about it) -
/// this row gets inserted in the *same* SaveChangesAsync call, same transaction, as the Order
/// itself. A separate background dispatcher (OutboxDispatcher) then publishes it, retrying
/// until it succeeds. The guarantee: if the order is in the database, the event WILL
/// eventually reach RabbitMQ, even if RabbitMQ was down at the exact moment the order was placed.
/// </summary>
public class OutboxMessage
{
    public int Id { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? PublishedAtUtc { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

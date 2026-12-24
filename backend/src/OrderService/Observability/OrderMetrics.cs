using System.Diagnostics.Metrics;

namespace OrderService.Observability;

/// <summary>
/// Custom business metrics, on top of the auto-instrumented ASP.NET Core/HttpClient/runtime
/// metrics - "how many requests per second" doesn't tell you "are orders actually succeeding."
/// Registered as a singleton so the same Meter/counters are reused across requests.
/// </summary>
public sealed class OrderMetrics
{
    public const string MeterName = "OrderService.Business";

    private readonly Counter<long> _ordersPlaced;
    private readonly Counter<long> _ordersRejected;
    private readonly Counter<long> _outboxPublished;
    private readonly Counter<long> _outboxFailures;

    public OrderMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _ordersPlaced = meter.CreateCounter<long>("orders.placed", description: "Number of orders successfully placed.");
        _ordersRejected = meter.CreateCounter<long>("orders.rejected", description: "Number of order attempts that did not result in an order, tagged by reason.");
        _outboxPublished = meter.CreateCounter<long>("outbox.published", description: "Number of outbox messages successfully published to RabbitMQ.");
        _outboxFailures = meter.CreateCounter<long>("outbox.publish_failures", description: "Number of outbox publish attempts that failed and will be retried.");
    }

    public void RecordOrderPlaced() => _ordersPlaced.Add(1);

    public void RecordOrderRejected(string reason) =>
        _ordersRejected.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void RecordOutboxPublished() => _outboxPublished.Add(1);

    public void RecordOutboxPublishFailure() => _outboxFailures.Add(1);
}

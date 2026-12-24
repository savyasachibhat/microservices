using System.Text;
using FluentAssertions;
using RabbitMQ.Client;

namespace TiffinExpress.Tests;

/// <summary>
/// Unit tests for the x-death header parsing in RabbitMqRetryTopology.GetRetryAttemptCount -
/// the one part of the DLQ/retry work that's testable without a real RabbitMQ broker. The
/// queue-declaration/TTL/dead-letter-routing side of this (see KitchenService's and
/// OrderService's RabbitMqRetryTopology.cs) is NOT covered here - that needs a real broker,
/// which wasn't available when this was written. These tests hand-build the x-death header in
/// the shape RabbitMQ.Client actually produces (a List&lt;object&gt; of
/// IDictionary&lt;string,object&gt;, with string values as byte[]), based on documented
/// RabbitMQ behavior, not a live capture - treat as "should be right," not "confirmed right."
/// </summary>
public class RabbitMqRetryTopologyTests
{
    private static BasicProperties PropertiesWithDeaths(params (string Queue, string Reason, long Count)[] deaths)
    {
        var deathList = deaths.Select(d => (object)new Dictionary<string, object>
        {
            ["queue"] = Encoding.UTF8.GetBytes(d.Queue),
            ["reason"] = Encoding.UTF8.GetBytes(d.Reason),
            ["count"] = d.Count,
        }).ToList();

        return new BasicProperties
        {
            Headers = new Dictionary<string, object?> { ["x-death"] = deathList },
        };
    }

    [Fact]
    public void GetRetryAttemptCount_NoXDeathHeader_ReturnsZero()
    {
        var properties = new BasicProperties();

        var count = KitchenService.Messaging.RabbitMqRetryTopology.GetRetryAttemptCount(properties, "kitchen.orders-placed");

        count.Should().Be(0);
    }

    [Fact]
    public void GetRetryAttemptCount_OneRejectionFromTheMainQueue_ReturnsThatCount()
    {
        var properties = PropertiesWithDeaths(("kitchen.orders-placed", "rejected", 1));

        var count = KitchenService.Messaging.RabbitMqRetryTopology.GetRetryAttemptCount(properties, "kitchen.orders-placed");

        count.Should().Be(1);
    }

    [Fact]
    public void GetRetryAttemptCount_IgnoresDeathsFromOtherQueuesOrReasons()
    {
        var properties = PropertiesWithDeaths(
            ("kitchen.orders-placed.retry", "expired", 5), // the retry queue's own TTL expiry, not a rejection from the main queue
            ("some-other-queue", "rejected", 9));

        var count = KitchenService.Messaging.RabbitMqRetryTopology.GetRetryAttemptCount(properties, "kitchen.orders-placed");

        count.Should().Be(0);
    }

    [Fact]
    public void GetRetryAttemptCount_SameParsingLogic_WorksForOrderServicesCopy()
    {
        var properties = PropertiesWithDeaths(("orders.kitchen-status", "rejected", 2));

        var count = OrderService.Messaging.RabbitMqRetryTopology.GetRetryAttemptCount(properties, "orders.kitchen-status");

        count.Should().Be(2);
    }
}

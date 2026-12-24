using System.Text;
using RabbitMQ.Client;

namespace OrderService.Messaging;

/// <summary>
/// TTL-based retry + dead-letter queue for KitchenStatusConsumer. RabbitMQ has no built-in
/// "retry after N seconds" feature without the (non-default) delayed-message plugin, so this
/// is the standard workaround: a failed message gets dead-lettered into a side "retry" queue
/// that holds it for a fixed TTL, then RabbitMQ automatically dead-letters it *again* once the
/// TTL expires - landing it right back in the main queue for another attempt. After
/// <see cref="MaxRetries"/> attempts, it goes to a terminal DLQ instead of retrying forever.
///
/// NOT LIVE-VERIFIED: no RabbitMQ broker is available in the environment this was written in
/// (no Docker, no native install, nothing listening on :5672). The topology and x-death
/// parsing below are written to the documented RabbitMQ behavior, but this needs a real broker
/// to confirm before trusting it. See KitchenService's identical twin of this file for the
/// same caveat on the other side of the order flow.
///
/// Operational note: if `orders.kitchen-status` already exists from a previous run (without
/// these dead-letter arguments), RabbitMQ will refuse to redeclare it with different
/// arguments (406 PRECONDITION_FAILED). Delete the existing queue first (management UI or
/// `rabbitmqctl delete_queue orders.kitchen-status`) before running this version.
/// </summary>
public static class RabbitMqRetryTopology
{
    public const int MaxRetries = 3;

    public const string RetryExchangeName = "orders.kitchen-status.retry-exchange";
    public const string RetryQueueName = "orders.kitchen-status.retry";
    public const string DeadLetterQueueName = "orders.kitchen-status.dlq";
    private const string RetryRoutingKey = "retry";

    /// <summary>
    /// Declares the full retry topology and returns the dead-letter arguments the main queue
    /// needs. Call this before declaring the main queue so the exchange/queue it points to
    /// already exist.
    /// </summary>
    public static async Task<Dictionary<string, object?>> DeclareAsync(IChannel channel, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(
            exchange: RetryExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: RetryQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-message-ttl"] = 10_000, // 10s parking before the retry is attempted again
                ["x-dead-letter-exchange"] = RabbitMqOrderEventPublisher.ExchangeName,
                ["x-dead-letter-routing-key"] = KitchenStatusConsumer.RoutingKey,
            },
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RetryQueueName,
            exchange: RetryExchangeName,
            routingKey: RetryRoutingKey,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: DeadLetterQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken);

        return new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = RetryExchangeName,
            ["x-dead-letter-routing-key"] = RetryRoutingKey,
        };
    }

    /// <summary>
    /// Publishes a failed-too-many-times message straight to the terminal DLQ, preserving its
    /// original headers (including the full x-death history) for later inspection.
    /// </summary>
    public static Task PublishToDeadLetterQueueAsync(
        IChannel channel,
        ReadOnlyMemory<byte> body,
        IReadOnlyBasicProperties originalProperties,
        CancellationToken cancellationToken) =>
        channel.BasicPublishAsync(
            exchange: string.Empty, // default exchange routes directly to the queue named by routingKey
            routingKey: DeadLetterQueueName,
            mandatory: false,
            basicProperties: new BasicProperties
            {
                Persistent = true,
                Headers = originalProperties.Headers,
            },
            body: body,
            cancellationToken: cancellationToken).AsTask();

    /// <summary>
    /// How many times this exact message has already been dead-lettered out of
    /// <paramref name="mainQueueName"/> for being rejected - read from RabbitMQ's own
    /// automatically-maintained "x-death" header array, not a custom counter. Returns 0 if the
    /// message has never been retried before (first attempt).
    /// </summary>
    public static int GetRetryAttemptCount(IReadOnlyBasicProperties properties, string mainQueueName)
    {
        if (properties.Headers is null || !properties.Headers.TryGetValue("x-death", out var raw) || raw is not List<object> deaths)
        {
            return 0;
        }

        var total = 0;
        foreach (var entry in deaths)
        {
            if (entry is not IDictionary<string, object> death)
            {
                continue;
            }

            var queue = DecodeString(death.TryGetValue("queue", out var queueObj) ? queueObj : null);
            var reason = DecodeString(death.TryGetValue("reason", out var reasonObj) ? reasonObj : null);

            if (queue == mainQueueName && reason == "rejected" && death.TryGetValue("count", out var countObj) && countObj is long count)
            {
                total += (int)count;
            }
        }

        return total;
    }

    private static string? DecodeString(object? value) => value switch
    {
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        string s => s,
        null => null,
        _ => value.ToString(),
    };
}

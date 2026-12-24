using Microsoft.Extensions.Diagnostics.HealthChecks;
using RabbitMQ.Client;

namespace KitchenService.HealthChecks;

/// <summary>
/// Actually opens a connection to RabbitMQ and closes it again, rather than just checking
/// config is present - this is what makes the health check mean something (replaces the old
/// `/health` endpoint, which reported "Healthy" unconditionally regardless of whether
/// RabbitMQ was reachable). See OrderService's identical twin of this file for the same
/// reasoning on why this is self-contained rather than a community health-check package.
/// </summary>
public sealed class RabbitMqHealthCheck(IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var amqpUri = configuration.GetConnectionString("RabbitMq") ?? "amqp://guest:guest@localhost:5672/";

        try
        {
            var factory = new ConnectionFactory
            {
                Uri = new Uri(amqpUri),
                ContinuationTimeout = TimeSpan.FromSeconds(3),
            };

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

            await using var connection = await factory.CreateConnectionAsync(timeoutCts.Token);
            return HealthCheckResult.Healthy("Connected to RabbitMQ.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Could not connect to RabbitMQ.", ex);
        }
    }
}

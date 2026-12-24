using Microsoft.Extensions.Diagnostics.HealthChecks;
using RabbitMQ.Client;

namespace OrderService.HealthChecks;

/// <summary>
/// Actually opens a connection to RabbitMQ and closes it again, rather than just checking
/// config is present - this is what makes the health check mean something (replaces the old
/// `/health` endpoint, which reported "Healthy" unconditionally regardless of whether
/// RabbitMQ was reachable). A community health-check package (AspNetCore.HealthChecks.Rabbitmq)
/// exists, but its RabbitMQ.Client version compatibility wasn't something that could be
/// verified live here (no broker available to test against) - a small self-contained check
/// using the exact RabbitMQ.Client version already in this project avoids that risk entirely.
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

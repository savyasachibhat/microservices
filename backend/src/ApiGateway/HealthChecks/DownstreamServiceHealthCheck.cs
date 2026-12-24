using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ApiGateway.HealthChecks;

/// <summary>
/// Pings a downstream service's own /health endpoint. This is a separate, human-visible
/// aggregated view on top of YARP's own active health checks (config-driven via each
/// cluster's HealthCheck.Active block in appsettings.json - YARP registers the monitor
/// automatically from AddReverseProxy() itself in this version, there's no public builder
/// method to opt in with) - YARP's checks only affect routing decisions internally and aren't
/// exposed through this endpoint on their own.
///
/// Timeout is deliberately longer than OrderService's own internal MenuServiceHealthCheck
/// timeout (1.5s) - found live that using the same number at both layers meant a slow-but-
/// real "Degraded" from OrderService's own /health could still blow past *this* check's
/// budget, making a merely-degraded service look fully unreachable from the gateway's view.
/// </summary>
public sealed class DownstreamServiceHealthCheck(
    string serviceName,
    string baseUrl,
    IHttpClientFactory httpClientFactory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = httpClientFactory.CreateClient(nameof(DownstreamServiceHealthCheck));
            client.Timeout = TimeSpan.FromSeconds(4);

            using var response = await client.GetAsync($"{baseUrl}/health", cancellationToken);

            // ASP.NET Core's health-check middleware returns HTTP 200 for both Healthy *and*
            // Degraded overall status (only Unhealthy maps to 503 by default) - checking just
            // the status code would flatten "OrderService is fine but its MenuService
            // dependency is degraded" into a plain "Healthy," losing exactly the nuance this
            // whole feature exists to surface. Parsing the real status out of the body instead.
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            string? downstreamStatus = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                downstreamStatus = doc.RootElement.GetProperty("status").GetString();
            }
            catch (JsonException)
            {
                // Not JSON, or missing the expected shape - fall through to the status-code-only check below.
            }

            return (response.IsSuccessStatusCode, downstreamStatus) switch
            {
                (true, "Healthy") => HealthCheckResult.Healthy($"{serviceName} is healthy."),
                (true, "Degraded") => HealthCheckResult.Degraded($"{serviceName} reports itself as degraded - see its own /health for which dependency."),
                (true, _) => HealthCheckResult.Healthy($"{serviceName} responded to /health."),
                _ => HealthCheckResult.Unhealthy($"{serviceName} responded with status {(int)response.StatusCode}."),
            };
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy($"{serviceName} is unreachable.", ex);
        }
    }
}

using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace OrderService.HealthChecks;

/// <summary>
/// Pings MenuService's own /health endpoint directly - a plain HttpClient with its own short
/// timeout, not the resilience-wrapped IMenuServiceClient, since a health check should report
/// the real current state immediately rather than retry/circuit-break on it.
///
/// Found live: this originally used a 3s timeout, same as ApiGateway's own
/// DownstreamServiceHealthCheck timeout for calling OrderService's /health. That's a
/// cascading-timeout bug, not a coincidence of matching numbers - when MenuService was down,
/// this check correctly took ~3s to give up and report OrderService as "Degraded," but that
/// pushed OrderService's own /health response past the Gateway's 3s budget for calling *it*,
/// so the Gateway incorrectly reported OrderService as fully "Unreachable" instead of
/// "Degraded." Inner health checks need a meaningfully shorter timeout than whatever is
/// calling them, with real margin - not the same number.
/// </summary>
public sealed class MenuServiceHealthCheck(IHttpClientFactory httpClientFactory, IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var menuServiceUrl = configuration["Services:MenuServiceUrl"] ?? "http://localhost:5101";

        try
        {
            using var client = httpClientFactory.CreateClient(nameof(MenuServiceHealthCheck));
            client.BaseAddress = new Uri(menuServiceUrl);
            client.Timeout = TimeSpan.FromSeconds(1.5);

            using var response = await client.GetAsync("/health", cancellationToken);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy("MenuService responded to /health.")
                : HealthCheckResult.Degraded($"MenuService responded with status {(int)response.StatusCode}.");
        }
        catch (Exception ex)
        {
            // Degraded, not Unhealthy: MenuService being down doesn't stop OrderService from
            // serving existing orders (GET /api/orders, /api/orders/{id}) - only new order
            // placement is affected, and the circuit breaker already handles that gracefully.
            return HealthCheckResult.Degraded("MenuService is unreachable - new order placement will fail until it recovers.", ex);
        }
    }
}

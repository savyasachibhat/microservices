using System.Net;
using System.Net.Http.Json;
using OrderService.Models.Dtos;

namespace OrderService.Services;

// Synchronous service-to-service HTTP client calling MenuService.
// X-Correlation-Id is forwarded by CorrelationIdDelegatingHandler, and W3C traceparent
// is forwarded automatically by OpenTelemetry's HttpClient instrumentation.
public sealed class MenuServiceClient(HttpClient httpClient, ILogger<MenuServiceClient> logger) : IMenuServiceClient
{
    public async Task<MenuItemSnapshot?> GetMenuItemAsync(int menuItemId, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Calling MenuService synchronously for menu item {MenuItemId}", menuItemId);

        using var response = await httpClient.GetAsync($"/api/menu/{menuItemId}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<MenuItemSnapshot>(cancellationToken: cancellationToken);
    }
}

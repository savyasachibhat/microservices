using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TiffinExpress.Tests;

public class ApiGatewayTests : IClassFixture<WebApplicationFactory<ApiGateway.Program>>
{
    private readonly HttpClient _client;

    public ApiGatewayTests(WebApplicationFactory<ApiGateway.Program> factory)
    {
        _client = factory.CreateClient();
    }

    // Correlation-ID propagation is tested against "/" rather than "/health", on purpose:
    // "/health" now genuinely depends on the 3 downstream services being reachable (see
    // Health_ReportsEachDownstreamServiceByName below), which isn't true in this isolated
    // WebApplicationFactory test - "/" always succeeds regardless, and the correlation-ID
    // middleware runs the same way for every request either way.
    [Fact]
    public async Task Root_GeneratesCorrelationId()
    {
        var response = await _client.GetAsync("/");

        response.EnsureSuccessStatusCode();
        response.Headers.TryGetValues("X-Correlation-Id", out var values).Should().BeTrue();
        values!.Single().Should().StartWith("req-");
    }

    [Fact]
    public async Task Root_PreservesCallerSuppliedCorrelationId()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("X-Correlation-Id", "req-custom-12345");

        var response = await _client.SendAsync(request);

        response.EnsureSuccessStatusCode();
        response.Headers.GetValues("X-Correlation-Id").Single().Should().Be("req-custom-12345");
    }

    [Fact]
    public async Task Health_ReportsEachDownstreamServiceByName()
    {
        // No downstream services are actually running in this isolated test, so the real
        // expectation is "Unhealthy" (503) with each one named individually - not "Healthy"
        // the way the old hardcoded /health endpoint used to claim regardless of reality.
        var response = await _client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        var checkNames = json.RootElement.GetProperty("checks").EnumerateArray()
            .Select(c => c.GetProperty("name").GetString())
            .ToList();

        checkNames.Should().BeEquivalentTo(["menu-service", "order-service", "kitchen-service"]);
    }
}

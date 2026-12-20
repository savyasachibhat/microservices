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

    [Fact]
    public async Task Health_ReturnsHealthyAndGeneratesCorrelationId()
    {
        var response = await _client.GetAsync("/health");

        response.EnsureSuccessStatusCode();
        response.Headers.TryGetValues("X-Correlation-Id", out var values).Should().BeTrue();
        values!.Single().Should().StartWith("req-");
    }

    [Fact]
    public async Task Health_PreservesCallerSuppliedCorrelationId()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("X-Correlation-Id", "req-custom-12345");

        var response = await _client.SendAsync(request);

        response.EnsureSuccessStatusCode();
        response.Headers.GetValues("X-Correlation-Id").Single().Should().Be("req-custom-12345");
    }
}

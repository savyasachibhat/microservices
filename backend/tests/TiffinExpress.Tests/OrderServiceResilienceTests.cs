using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OrderService.Models.Dtos;
using OrderService.Services;

namespace TiffinExpress.Tests;

/// <summary>
/// Exercises the real Polly resilience pipeline on the MenuService HttpClient (retry ->
/// circuit breaker -> per-attempt timeout, configured in OrderService's Program.cs) - unlike
/// OrderServiceTests.CreateOrder_MenuServiceDown_Returns503, which replaces IMenuServiceClient
/// entirely and never touches the pipeline at all. Only the innermost primary HTTP handler is
/// replaced here (a fake that always throws, counting how many times it's actually invoked);
/// every DelegatingHandler and resilience handler registered in Program.cs still runs for real.
/// </summary>
public class OrderServiceResilienceTests
{
    private sealed class CountingFailingHandler(Action onInvoked) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onInvoked();
            throw new HttpRequestException("Simulated connection refused - MenuService is down");
        }
    }

    [Fact]
    public async Task RealPipeline_RetriesThenOpensCircuit_SoSubsequentCallsFailFastWithoutHittingTheNetwork()
    {
        var attemptCount = 0;

        using var factory = new WebApplicationFactory<OrderService.Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("Database:Provider", "InMemory");
                builder.UseSetting("Database:InMemoryName", $"OrderResilienceTest_{Guid.NewGuid():N}");
                builder.UseSetting("Messaging:Provider", "InMemory");
                builder.ConfigureServices(services =>
                {
                    // Does NOT remove IMenuServiceClient - the real MenuServiceClient and the
                    // real resilience pipeline from Program.cs both stay wired up. Only the
                    // innermost primary handler (the actual socket call) is swapped out.
                    services.AddHttpClient<IMenuServiceClient, MenuServiceClient>()
                        .ConfigurePrimaryHttpMessageHandler(() => new CountingFailingHandler(() => Interlocked.Increment(ref attemptCount)));
                });
            });

        using var client = factory.CreateClient();

        // First request: retries exhaust (MaxRetryAttempts: 3, so 1 initial + 3 retries = 4
        // real attempts at the fake handler), then the circuit breaker's failure ratio trips
        // and opens based on those failures.
        var firstResponse = await client.PostAsJsonAsync("/api/orders", new CreateOrderRequest("Kavya Reddy", 1, 1, null));
        firstResponse.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        var attemptsAfterFirstRequest = attemptCount;
        attemptsAfterFirstRequest.Should().BeGreaterThan(1, "a single failed attempt with no retry would mean the retry policy never actually ran");

        // Second request, immediately after: if the circuit is open, Polly short-circuits
        // before the fake handler is ever invoked again - the attempt count must not grow.
        var secondResponse = await client.PostAsJsonAsync("/api/orders", new CreateOrderRequest("Kavya Reddy", 1, 1, null));
        secondResponse.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        attemptCount.Should().Be(
            attemptsAfterFirstRequest,
            "an open circuit should fail fast without invoking the handler again - if this grew, the circuit breaker isn't actually open");
    }
}

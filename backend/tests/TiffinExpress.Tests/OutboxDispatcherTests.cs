using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrderService.Data;
using OrderService.Events;
using OrderService.Messaging;
using OrderService.Models.Dtos;
using OrderService.Services;
using Microsoft.EntityFrameworkCore;

namespace TiffinExpress.Tests;

/// <summary>
/// Proves the actual point of the outbox pattern: the order is durably saved even when the
/// event publisher is failing at the moment the order is placed, and the event still reaches
/// the publisher once it recovers - without the client ever seeing an error for something that
/// isn't really their problem. This is what the old "save order, then separately publish, and
/// return 502 if publish fails" code could not do: here, a flaky publisher never costs the
/// order its 201, and nothing is lost.
/// </summary>
public class OutboxDispatcherTests
{
    private sealed class FakeMenuServiceClient(Func<int, Task<MenuItemSnapshot?>> handler) : IMenuServiceClient
    {
        public Task<MenuItemSnapshot?> GetMenuItemAsync(int menuItemId, CancellationToken cancellationToken = default)
            => handler(menuItemId);
    }

    // Fails the first `failuresBeforeSuccess` publish attempts, then succeeds and records what
    // got through - standing in for "RabbitMQ was briefly unreachable, then recovered."
    private sealed class FlakyThenRecoveringPublisher(int failuresBeforeSuccess) : IOrderEventPublisher
    {
        private int _attempts;
        public List<OrderPlacedEvent> Delivered { get; } = [];

        public Task PublishOrderPlacedAsync(OrderPlacedEvent orderPlacedEvent, CancellationToken cancellationToken = default)
        {
            var attempt = Interlocked.Increment(ref _attempts);
            if (attempt <= failuresBeforeSuccess)
            {
                throw new InvalidOperationException($"Simulated broker outage (attempt {attempt})");
            }

            Delivered.Add(orderPlacedEvent);
            return Task.CompletedTask;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }

        throw new TimeoutException($"Condition was not met within {timeout}.");
    }

    [Fact]
    public async Task OrderIsSavedImmediately_EvenThoughThePublisherIsFailing_AndTheEventArrivesOnceItRecovers()
    {
        var flakyPublisher = new FlakyThenRecoveringPublisher(failuresBeforeSuccess: 2);

        using var factory = new WebApplicationFactory<OrderService.Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("Database:Provider", "InMemory");
                builder.UseSetting("Database:InMemoryName", $"OutboxTest_{Guid.NewGuid():N}");
                builder.UseSetting("Messaging:Provider", "InMemory"); // irrelevant once IOrderEventPublisher is overridden below
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IMenuServiceClient>();
                    services.AddSingleton<IMenuServiceClient>(new FakeMenuServiceClient(id =>
                        Task.FromResult<MenuItemSnapshot?>(new MenuItemSnapshot(id, "Chole Bhature Plate", 180m, true))));

                    services.RemoveAll<IOrderEventPublisher>();
                    services.AddSingleton<IOrderEventPublisher>(flakyPublisher);
                });
            });

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/orders", new CreateOrderRequest("Meera Nair", 7, 2, null));

        // The order is saved and returned successfully immediately - the controller never
        // waits on the publisher at all anymore, let alone fails because it's flaky.
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await response.Content.ReadFromJsonAsync<OrderDto>();
        created.Should().NotBeNull();

        // Confirm it's really durably there, independent of the publisher's state.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
            (await db.Orders.AnyAsync(o => o.Id == created!.Id)).Should().BeTrue();

            var outboxMessage = await db.OutboxMessages.FirstAsync(m => m.CorrelationId == created!.CorrelationId);
            outboxMessage.PublishedAtUtc.Should().BeNull("the dispatcher hasn't had a chance to run yet, or is still failing");
        }

        // OutboxDispatcher polls every 2s and retries on failure (2 simulated failures here) -
        // give it enough cycles to succeed, same generous-timeout pattern as the other
        // outbox-dependent test in this suite.
        await WaitUntilAsync(() => flakyPublisher.Delivered.Any(e => e.OrderId == created!.Id), timeout: TimeSpan.FromSeconds(10));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
            var outboxMessage = await db.OutboxMessages.FirstAsync(m => m.CorrelationId == created!.CorrelationId);
            outboxMessage.PublishedAtUtc.Should().NotBeNull();
            outboxMessage.Attempts.Should().Be(2, "it should have recorded exactly the 2 simulated failures before succeeding");
        }
    }
}

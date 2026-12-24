using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrderService.Messaging;
using OrderService.Models.Dtos;
using OrderService.Services;

namespace TiffinExpress.Tests;

public class OrderServiceTests
{
    private sealed class FakeMenuServiceClient(Func<int, Task<MenuItemSnapshot?>> handler) : IMenuServiceClient
    {
        public Task<MenuItemSnapshot?> GetMenuItemAsync(int menuItemId, CancellationToken cancellationToken = default)
            => handler(menuItemId);
    }

    private static WebApplicationFactory<OrderService.Program> CreateFactory(Func<int, Task<MenuItemSnapshot?>> menuHandler) =>
        new WebApplicationFactory<OrderService.Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("Database:Provider", "InMemory");
                builder.UseSetting("Database:InMemoryName", $"OrderTest_{Guid.NewGuid():N}");
                builder.UseSetting("Messaging:Provider", "InMemory");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IMenuServiceClient>();
                    services.AddSingleton<IMenuServiceClient>(new FakeMenuServiceClient(menuHandler));
                });
            });

    [Fact]
    public async Task CreateOrder_UsesMenuServicePrice_PreservesCorrelationId_AndPublishesEvent()
    {
        using var factory = CreateFactory(id => Task.FromResult<MenuItemSnapshot?>(
            new MenuItemSnapshot(id, "Masala Dosa Combo", 150m, true)));
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest("Rohan Iyer", 2, 3, "Extra sambar"))
        };
        request.Headers.Add("X-Correlation-Id", "req-order-trace-01");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.GetValues("X-Correlation-Id").Single().Should().Be("req-order-trace-01");

        var created = await response.Content.ReadFromJsonAsync<OrderDto>();
        created.Should().NotBeNull();
        created!.ItemName.Should().Be("Masala Dosa Combo");
        created.UnitPrice.Should().Be(150m);
        created.TotalAmount.Should().Be(450m);
        created.CorrelationId.Should().Be("req-order-trace-01");

        // Publish is no longer synchronous with the request now that OrdersController writes
        // an OutboxMessage instead of calling the publisher directly (the outbox pattern -
        // see OrderDbContext/OutboxDispatcher) - OutboxDispatcher's background polling loop
        // (every 2s) is what actually calls IOrderEventPublisher, so this has to wait for it
        // rather than assert immediately.
        var bus = factory.Services.GetRequiredService<InMemoryOrderEventBus>();
        await WaitUntilAsync(() => bus.PublishedOrders.Any(e => e.OrderId == created.Id), timeout: TimeSpan.FromSeconds(5));

        bus.PublishedOrders.Should().ContainSingle(e =>
            e.OrderId == created.Id &&
            e.CustomerName == "Rohan Iyer" &&
            e.CorrelationId == "req-order-trace-01");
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
    public async Task CreateOrder_SoldOutMenuItem_Returns409AndPublishesNothing()
    {
        using var factory = CreateFactory(id => Task.FromResult<MenuItemSnapshot?>(
            new MenuItemSnapshot(id, "Rajma Chawal Bowl", 160m, false)));
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/orders", new CreateOrderRequest("Neha Patel", 4, 1, null));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var bus = factory.Services.GetRequiredService<InMemoryOrderEventBus>();
        bus.PublishedOrders.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateOrder_UnknownMenuItem_Returns404()
    {
        using var factory = CreateFactory(_ => Task.FromResult<MenuItemSnapshot?>(null));
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/orders", new CreateOrderRequest("Ananya Nair", 999, 1, null));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CreateOrder_MenuServiceDown_Returns503()
    {
        using var factory = CreateFactory(_ => throw new HttpRequestException("Connection refused"));
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/orders", new CreateOrderRequest("Vikram Joshi", 1, 1, null));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }
}

using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KitchenService.Messaging;
using KitchenService.Models.Dtos;
using KitchenService.Models.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace TiffinExpress.Tests;

public class KitchenServiceTests
{
    private static WebApplicationFactory<KitchenService.Program> CreateFactory() =>
        new WebApplicationFactory<KitchenService.Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("Database:Provider", "InMemory");
                builder.UseSetting("Database:InMemoryName", $"KitchenTest_{Guid.NewGuid():N}");
                builder.UseSetting("Messaging:Provider", "InMemory");
            });

    [Fact]
    public void TicketStatuses_FollowExpectedWorkflow()
    {
        TicketStatuses.Next(TicketStatuses.Queued).Should().Be(TicketStatuses.Preparing);
        TicketStatuses.Next(TicketStatuses.Preparing).Should().Be(TicketStatuses.Ready);
        TicketStatuses.Next(TicketStatuses.Ready).Should().Be(TicketStatuses.Delivered);
        TicketStatuses.Next(TicketStatuses.Delivered).Should().BeNull();
    }

    [Fact]
    public async Task AdvanceTicket_MovesStatusAndPublishesEventWithOriginalCorrelationId()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/kitchen/tickets/2/advance", null);
        response.EnsureSuccessStatusCode();

        var updated = await response.Content.ReadFromJsonAsync<KitchenTicketDto>();
        updated!.Status.Should().Be(TicketStatuses.Preparing);
        updated.CorrelationId.Should().Be("req-seed00000002");

        var bus = factory.Services.GetRequiredService<InMemoryKitchenEventBus>();
        bus.PublishedUpdates.Should().ContainSingle(e =>
            e.OrderId == 2 &&
            e.NewStatus == TicketStatuses.Preparing &&
            e.CorrelationId == "req-seed00000002");
    }

    [Fact]
    public async Task AdvanceTicket_AlreadyDelivered_Returns409()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // Order 1 starts at Preparing -> Ready -> Delivered
        (await client.PostAsync("/api/kitchen/tickets/1/advance", null)).EnsureSuccessStatusCode();
        (await client.PostAsync("/api/kitchen/tickets/1/advance", null)).EnsureSuccessStatusCode();

        var extra = await client.PostAsync("/api/kitchen/tickets/1/advance", null);
        extra.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AdvanceTicket_UnknownOrder_Returns404()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/kitchen/tickets/999/advance", null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

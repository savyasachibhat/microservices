using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MenuService.Models.Dtos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace TiffinExpress.Tests;

public class MenuServiceTests
{
    private static WebApplicationFactory<MenuService.Program> CreateFactory() =>
        new WebApplicationFactory<MenuService.Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("Database:Provider", "InMemory");
                builder.UseSetting("Database:InMemoryName", $"MenuTest_{Guid.NewGuid():N}");
            });

    [Fact]
    public async Task GetAll_ReturnsSeededIndianTiffinItems()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var items = await client.GetFromJsonAsync<List<MenuItemDto>>("/api/menu");

        items.Should().NotBeNull();
        items!.Count.Should().Be(6);
        items.Should().Contain(i => i.Name == "Paneer Butter Masala Meal");
    }

    [Fact]
    public async Task GetById_UnknownItem_Returns404()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/menu/999");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task UpdateAvailability_TogglesItemFlag()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var patchResponse = await client.PatchAsJsonAsync("/api/menu/1/availability", new UpdateAvailabilityRequest(false));
        patchResponse.EnsureSuccessStatusCode();

        var updated = await patchResponse.Content.ReadFromJsonAsync<MenuItemDto>();
        updated!.IsAvailable.Should().BeFalse();

        var fetched = await client.GetFromJsonAsync<MenuItemDto>("/api/menu/1");
        fetched!.IsAvailable.Should().BeFalse();
    }
}

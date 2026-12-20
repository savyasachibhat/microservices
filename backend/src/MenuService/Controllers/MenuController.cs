using MenuService.Data;
using MenuService.Models.Dtos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MenuService.Controllers;

[ApiController]
[Route("api/menu")]
public class MenuController(MenuDbContext db, ILogger<MenuController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<MenuItemDto>>> GetAll()
    {
        var items = await db.MenuItems
            .AsNoTracking()
            .OrderBy(m => m.Id)
            .Select(m => new MenuItemDto(m.Id, m.Name, m.Category, m.Description, m.Price, m.PrepMinutes, m.IsAvailable))
            .ToListAsync();

        logger.LogInformation("Returned {Count} menu items", items.Count);
        return Ok(items);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<MenuItemDto>> GetById(int id)
    {
        var item = await db.MenuItems.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id);
        if (item is null)
        {
            logger.LogWarning("Menu item {MenuItemId} was not found", id);
            return NotFound(new { message = $"Menu item {id} not found." });
        }

        logger.LogInformation("Fetched menu item {MenuItemId} ({MenuItemName}) at price {Price}", item.Id, item.Name, item.Price);
        return Ok(new MenuItemDto(item.Id, item.Name, item.Category, item.Description, item.Price, item.PrepMinutes, item.IsAvailable));
    }

    [HttpPatch("{id:int}/availability")]
    public async Task<ActionResult<MenuItemDto>> UpdateAvailability(int id, [FromBody] UpdateAvailabilityRequest request)
    {
        var item = await db.MenuItems.FirstOrDefaultAsync(m => m.Id == id);
        if (item is null)
        {
            return NotFound(new { message = $"Menu item {id} not found." });
        }

        item.IsAvailable = request.IsAvailable;
        await db.SaveChangesAsync();

        logger.LogInformation("Updated menu item {MenuItemId} availability to {IsAvailable}", item.Id, item.IsAvailable);
        return Ok(new MenuItemDto(item.Id, item.Name, item.Category, item.Description, item.Price, item.PrepMinutes, item.IsAvailable));
    }
}

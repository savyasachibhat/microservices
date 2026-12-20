using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OrderService.Data;
using OrderService.Events;
using OrderService.Messaging;
using OrderService.Middleware;
using OrderService.Models.Dtos;
using OrderService.Models.Entities;
using OrderService.Services;

namespace OrderService.Controllers;

[ApiController]
[Route("api/orders")]
public class OrdersController(
    OrderDbContext db,
    IMenuServiceClient menuClient,
    IOrderEventPublisher eventPublisher,
    ILogger<OrdersController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<OrderDto>>> GetAll()
    {
        var orders = await db.Orders
            .AsNoTracking()
            .OrderByDescending(o => o.PlacedAtUtc)
            .Take(50)
            .Select(o => ToDto(o))
            .ToListAsync();

        return Ok(orders);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<OrderDto>> GetById(int id)
    {
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
        {
            return NotFound(new { message = $"Order {id} not found." });
        }

        return Ok(ToDto(order));
    }

    [HttpPost]
    public async Task<ActionResult<OrderDto>> Create([FromBody] CreateOrderRequest request, CancellationToken cancellationToken)
    {
        var correlationId = HttpContext.Items[CorrelationIdMiddleware.HeaderName]?.ToString() ?? $"req-{Guid.NewGuid():N}"[..16];
        var traceId = Activity.Current?.TraceId.ToString() ?? "none";

        MenuItemSnapshot? menuItem;
        try
        {
            // Sync HTTP call to MenuService: verify the dish exists, is available, and get the real price.
            // Never trust a price sent from the frontend.
            menuItem = await menuClient.GetMenuItemAsync(request.MenuItemId, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "MenuService is unreachable while placing order for {CustomerName}", request.CustomerName);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "MenuService is temporarily unavailable. Please try again."
            });
        }

        if (menuItem is null)
        {
            return NotFound(new { message = $"Menu item {request.MenuItemId} does not exist." });
        }

        if (!menuItem.IsAvailable)
        {
            return Conflict(new { message = $"{menuItem.Name} is currently sold out." });
        }

        var now = DateTime.UtcNow;
        var order = new Order
        {
            CustomerName = request.CustomerName.Trim(),
            MenuItemId = menuItem.Id,
            ItemName = menuItem.Name,
            UnitPrice = menuItem.Price,
            Quantity = request.Quantity,
            TotalAmount = menuItem.Price * request.Quantity,
            DeliveryNote = string.IsNullOrWhiteSpace(request.DeliveryNote) ? null : request.DeliveryNote.Trim(),
            Status = OrderStatuses.Confirmed,
            CorrelationId = correlationId,
            TraceId = traceId,
            PlacedAtUtc = now,
            UpdatedAtUtc = now
        };

        db.Orders.Add(order);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Order {OrderId} saved for {CustomerName}: {Quantity}x {ItemName} (Total ₹{Total})",
            order.Id,
            order.CustomerName,
            order.Quantity,
            order.ItemName,
            order.TotalAmount);

        var orderPlaced = new OrderPlacedEvent(
            order.Id,
            order.CustomerName,
            order.MenuItemId,
            order.ItemName,
            order.Quantity,
            order.TotalAmount,
            order.DeliveryNote,
            correlationId,
            now);

        try
        {
            await eventPublisher.PublishOrderPlacedAsync(orderPlaced, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Order {OrderId} saved, but publishing OrderPlacedEvent failed", order.Id);
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                message = "Order was saved, but notifying KitchenService failed. Is RabbitMQ running?",
                order = ToDto(order)
            });
        }

        return CreatedAtAction(nameof(GetById), new { id = order.Id }, ToDto(order));
    }

    private static OrderDto ToDto(Order o) => new(
        o.Id,
        o.CustomerName,
        o.MenuItemId,
        o.ItemName,
        o.UnitPrice,
        o.Quantity,
        o.TotalAmount,
        o.DeliveryNote,
        o.Status,
        o.CorrelationId,
        o.TraceId,
        o.PlacedAtUtc,
        o.UpdatedAtUtc);
}

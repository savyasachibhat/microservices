using KitchenService.Data;
using KitchenService.Events;
using KitchenService.Messaging;
using KitchenService.Models.Dtos;
using KitchenService.Models.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KitchenService.Controllers;

[ApiController]
[Route("api/kitchen")]
public class KitchenController(
    KitchenDbContext db,
    IKitchenEventPublisher eventPublisher,
    ILogger<KitchenController> logger) : ControllerBase
{
    [HttpGet("tickets")]
    public async Task<ActionResult<IReadOnlyList<KitchenTicketDto>>> GetTickets()
    {
        var tickets = await db.KitchenTickets
            .AsNoTracking()
            .OrderByDescending(t => t.ReceivedAtUtc)
            .Take(50)
            .Select(t => ToDto(t))
            .ToListAsync();

        return Ok(tickets);
    }

    [HttpPost("tickets/{orderId:int}/advance")]
    public async Task<ActionResult<KitchenTicketDto>> Advance(int orderId, CancellationToken cancellationToken)
    {
        var ticket = await db.KitchenTickets.FirstOrDefaultAsync(t => t.OrderId == orderId, cancellationToken);
        if (ticket is null)
        {
            return NotFound(new { message = $"Kitchen ticket for order {orderId} not found." });
        }

        var nextStatus = TicketStatuses.Next(ticket.Status);
        if (nextStatus is null)
        {
            return Conflict(new { message = $"Order {orderId} is already {ticket.Status}." });
        }

        ticket.Status = nextStatus;
        ticket.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Advanced kitchen ticket for order {OrderId} to {Status}", ticket.OrderId, ticket.Status);

        var statusEvent = new KitchenStatusChangedEvent(
            ticket.OrderId,
            ticket.Status,
            ticket.CorrelationId,
            ticket.UpdatedAtUtc);

        await eventPublisher.PublishStatusChangedAsync(statusEvent, cancellationToken);

        return Ok(ToDto(ticket));
    }

    private static KitchenTicketDto ToDto(KitchenTicket t) => new(
        t.Id,
        t.OrderId,
        t.CustomerName,
        t.ItemName,
        t.Quantity,
        t.DeliveryNote,
        t.Status,
        t.CorrelationId,
        t.ReceivedAtUtc,
        t.UpdatedAtUtc,
        TicketStatuses.Next(t.Status) is not null);
}

using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using OrderService.Data;
using OrderService.Events;
using OrderService.Models.Dtos;
using OrderService.Models.Entities;
using OrderService.Observability;
using OrderService.Services;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace OrderService.Orders;

/// <summary>
/// CQRS command: everything needed to place an order, with nothing left implicit in
/// HttpContext - the handler below doesn't know or care that this came from an HTTP request,
/// which is the actual point of separating commands from controllers (independently testable,
/// reusable from a different entry point - a message consumer, a CLI, a scheduled job - without
/// dragging ASP.NET Core along).
/// </summary>
public sealed record PlaceOrderCommand(
    string CustomerName,
    int MenuItemId,
    int Quantity,
    string? DeliveryNote,
    string CorrelationId,
    string TraceId) : IRequest<PlaceOrderResult>;

/// <summary>
/// A discriminated result instead of throwing or returning a bare DTO - the handler has
/// several distinct "didn't work" outcomes (circuit open, timeout, unreachable, not found,
/// sold out), each needing a different HTTP status once it reaches the controller. Keeping
/// that mapping in the controller (not the handler) is what keeps the handler HTTP-agnostic.
/// </summary>
public abstract record PlaceOrderResult
{
    public sealed record Success(OrderDto Order) : PlaceOrderResult;

    public sealed record Failure(int StatusCode, string Reason, string Message) : PlaceOrderResult;
}

public sealed class PlaceOrderCommandHandler(
    OrderDbContext db,
    IMenuServiceClient menuClient,
    OrderMetrics metrics,
    ILogger<PlaceOrderCommandHandler> logger) : IRequestHandler<PlaceOrderCommand, PlaceOrderResult>
{
    public async Task<PlaceOrderResult> Handle(PlaceOrderCommand request, CancellationToken cancellationToken)
    {
        MenuItemSnapshot? menuItem;
        try
        {
            // Sync HTTP call to MenuService: verify the dish exists, is available, and get the
            // real price. Never trust a price sent from the frontend. The resilience pipeline
            // on this HttpClient (retry -> circuit breaker -> per-attempt timeout, see
            // Program.cs) means a single blip self-heals silently; these three catches only
            // fire once retries are exhausted, the circuit is open, or an attempt genuinely hung.
            menuItem = await menuClient.GetMenuItemAsync(request.MenuItemId, cancellationToken);
        }
        catch (BrokenCircuitException ex)
        {
            logger.LogWarning(ex, "MenuService circuit is open - failing fast for {CustomerName}", request.CustomerName);
            metrics.RecordOrderRejected("menu_service_circuit_open");
            return new PlaceOrderResult.Failure(503, "menu_service_circuit_open", "MenuService is currently unavailable (circuit open). Please try again shortly.");
        }
        catch (TimeoutRejectedException ex)
        {
            logger.LogError(ex, "MenuService call timed out while placing order for {CustomerName}", request.CustomerName);
            metrics.RecordOrderRejected("menu_service_timeout");
            return new PlaceOrderResult.Failure(503, "menu_service_timeout", "MenuService did not respond in time. Please try again.");
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "MenuService is unreachable while placing order for {CustomerName}", request.CustomerName);
            metrics.RecordOrderRejected("menu_service_unreachable");
            return new PlaceOrderResult.Failure(503, "menu_service_unreachable", "MenuService is temporarily unavailable. Please try again.");
        }

        if (menuItem is null)
        {
            metrics.RecordOrderRejected("menu_item_not_found");
            return new PlaceOrderResult.Failure(404, "menu_item_not_found", $"Menu item {request.MenuItemId} does not exist.");
        }

        if (!menuItem.IsAvailable)
        {
            metrics.RecordOrderRejected("sold_out");
            return new PlaceOrderResult.Failure(409, "sold_out", $"{menuItem.Name} is currently sold out.");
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
            CorrelationId = request.CorrelationId,
            TraceId = request.TraceId,
            PlacedAtUtc = now,
            UpdatedAtUtc = now,
        };

        var orderPlaced = new OrderPlacedEvent(
            0, // corrected below once EF Core assigns the real Id
            order.CustomerName,
            order.MenuItemId,
            order.ItemName,
            order.Quantity,
            order.TotalAmount,
            order.DeliveryNote,
            request.CorrelationId,
            now);

        // Outbox pattern: Order and OutboxMessage are added to the same DbContext and saved in
        // one SaveChangesAsync call - one transaction. If this succeeds, the event will
        // eventually reach RabbitMQ (OutboxDispatcher retries indefinitely), even if RabbitMQ
        // happens to be down at this exact moment - no dual-write problem.
        var outboxMessage = new OutboxMessage
        {
            EventType = nameof(OrderPlacedEvent),
            Payload = JsonSerializer.Serialize(orderPlaced),
            CorrelationId = request.CorrelationId,
            CreatedAtUtc = now,
        };

        db.Orders.Add(order);
        db.OutboxMessages.Add(outboxMessage);
        await db.SaveChangesAsync(cancellationToken);

        // Order.Id is only populated by EF Core after SaveChangesAsync - correct the payload
        // and save again before anything could plausibly have been dispatched yet.
        outboxMessage.Payload = JsonSerializer.Serialize(orderPlaced with { OrderId = order.Id });
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Order {OrderId} saved for {CustomerName}: {Quantity}x {ItemName} (Total ₹{Total}) - queued for dispatch via outbox message {OutboxMessageId}",
            order.Id,
            order.CustomerName,
            order.Quantity,
            order.ItemName,
            order.TotalAmount,
            outboxMessage.Id);

        metrics.RecordOrderPlaced();
        return new PlaceOrderResult.Success(ToDto(order));
    }

    internal static OrderDto ToDto(Order o) => new(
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

using System.Diagnostics;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using OrderService.Middleware;
using OrderService.Models.Dtos;
using OrderService.Orders;

namespace OrderService.Controllers;

/// <summary>
/// CQRS: this controller does nothing but translate HTTP into a command/query and translate
/// the result back into an HTTP response - all the actual business logic (menu lookup,
/// resilience exception handling, the outbox write) lives in Orders/PlaceOrderCommand.cs,
/// Orders/GetOrderByIdQuery.cs, and Orders/GetAllOrdersQuery.cs, independent of ASP.NET Core.
/// </summary>
[ApiController]
[Route("api/orders")]
public class OrdersController(ISender sender) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<OrderDto>>> GetAll(CancellationToken cancellationToken)
    {
        var orders = await sender.Send(new GetAllOrdersQuery(), cancellationToken);
        return Ok(orders);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<OrderDto>> GetById(int id, CancellationToken cancellationToken)
    {
        var order = await sender.Send(new GetOrderByIdQuery(id), cancellationToken);
        return order is null
            ? NotFound(new { message = $"Order {id} not found." })
            : Ok(order);
    }

    [HttpPost]
    public async Task<ActionResult<OrderDto>> Create([FromBody] CreateOrderRequest request, CancellationToken cancellationToken)
    {
        var correlationId = HttpContext.Items[CorrelationIdMiddleware.HeaderName]?.ToString() ?? $"req-{Guid.NewGuid():N}"[..16];
        var traceId = Activity.Current?.TraceId.ToString() ?? "none";

        var command = new PlaceOrderCommand(request.CustomerName, request.MenuItemId, request.Quantity, request.DeliveryNote, correlationId, traceId);
        var result = await sender.Send(command, cancellationToken);

        return result switch
        {
            PlaceOrderResult.Success success => CreatedAtAction(nameof(GetById), new { id = success.Order.Id }, success.Order),
            PlaceOrderResult.Failure failure => StatusCode(failure.StatusCode, new { message = failure.Message }),
            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }
}

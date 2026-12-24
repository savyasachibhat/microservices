using MediatR;
using Microsoft.EntityFrameworkCore;
using OrderService.Data;
using OrderService.Models.Dtos;

namespace OrderService.Orders;

public sealed record GetOrderByIdQuery(int Id) : IRequest<OrderDto?>;

public sealed class GetOrderByIdQueryHandler(OrderDbContext db) : IRequestHandler<GetOrderByIdQuery, OrderDto?>
{
    public async Task<OrderDto?> Handle(GetOrderByIdQuery request, CancellationToken cancellationToken)
    {
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken);
        return order is null ? null : PlaceOrderCommandHandler.ToDto(order);
    }
}

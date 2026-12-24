using MediatR;
using Microsoft.EntityFrameworkCore;
using OrderService.Data;
using OrderService.Models.Dtos;

namespace OrderService.Orders;

public sealed record GetAllOrdersQuery : IRequest<IReadOnlyList<OrderDto>>;

public sealed class GetAllOrdersQueryHandler(OrderDbContext db) : IRequestHandler<GetAllOrdersQuery, IReadOnlyList<OrderDto>>
{
    public async Task<IReadOnlyList<OrderDto>> Handle(GetAllOrdersQuery request, CancellationToken cancellationToken)
    {
        var orders = await db.Orders
            .AsNoTracking()
            .OrderByDescending(o => o.PlacedAtUtc)
            .Take(50)
            .ToListAsync(cancellationToken);

        return orders.Select(PlaceOrderCommandHandler.ToDto).ToList();
    }
}

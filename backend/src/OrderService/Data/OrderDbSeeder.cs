using OrderService.Models.Entities;

namespace OrderService.Data;

public static class OrderDbSeeder
{
    public static void Seed(OrderDbContext db)
    {
        if (db.Orders.Any())
        {
            return;
        }

        var now = new DateTime(2026, 12, 20, 7, 30, 0, DateTimeKind.Utc);
        db.Orders.AddRange(
            new Order
            {
                Id = 1,
                CustomerName = "Aarav Sharma",
                MenuItemId = 1,
                ItemName = "Paneer Butter Masala Meal",
                UnitPrice = 220m,
                Quantity = 1,
                TotalAmount = 220m,
                DeliveryNote = "Less spicy please",
                Status = OrderStatuses.Preparing,
                CorrelationId = "req-seed00000001",
                TraceId = "seed-trace-0001",
                PlacedAtUtc = now.AddMinutes(-12),
                UpdatedAtUtc = now.AddMinutes(-6)
            },
            new Order
            {
                Id = 2,
                CustomerName = "Priya Kulkarni",
                MenuItemId = 2,
                ItemName = "Masala Dosa Combo",
                UnitPrice = 150m,
                Quantity = 2,
                TotalAmount = 300m,
                DeliveryNote = "Extra coconut chutney",
                Status = OrderStatuses.Confirmed,
                CorrelationId = "req-seed00000002",
                TraceId = "seed-trace-0002",
                PlacedAtUtc = now.AddMinutes(-5),
                UpdatedAtUtc = now.AddMinutes(-5)
            });

        db.SaveChanges();
    }
}

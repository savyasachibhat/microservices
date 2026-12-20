using KitchenService.Models.Entities;

namespace KitchenService.Data;

public static class KitchenDbSeeder
{
    public static void Seed(KitchenDbContext db)
    {
        if (db.KitchenTickets.Any())
        {
            return;
        }

        var now = new DateTime(2026, 12, 20, 7, 30, 0, DateTimeKind.Utc);
        db.KitchenTickets.AddRange(
            new KitchenTicket
            {
                Id = 1,
                OrderId = 1,
                CustomerName = "Aarav Sharma",
                ItemName = "Paneer Butter Masala Meal",
                Quantity = 1,
                DeliveryNote = "Less spicy please",
                Status = TicketStatuses.Preparing,
                CorrelationId = "req-seed00000001",
                ReceivedAtUtc = now.AddMinutes(-12),
                UpdatedAtUtc = now.AddMinutes(-6)
            },
            new KitchenTicket
            {
                Id = 2,
                OrderId = 2,
                CustomerName = "Priya Kulkarni",
                ItemName = "Masala Dosa Combo",
                Quantity = 2,
                DeliveryNote = "Extra coconut chutney",
                Status = TicketStatuses.Queued,
                CorrelationId = "req-seed00000002",
                ReceivedAtUtc = now.AddMinutes(-5),
                UpdatedAtUtc = now.AddMinutes(-5)
            });

        db.SaveChanges();
    }
}

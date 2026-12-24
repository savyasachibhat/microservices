using Microsoft.EntityFrameworkCore;
using OrderService.Models.Entities;

namespace OrderService.Data;

public class OrderDbContext(DbContextOptions<OrderDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>(entity =>
        {
            entity.Property(o => o.CustomerName).HasMaxLength(100).IsRequired();
            entity.Property(o => o.ItemName).HasMaxLength(120).IsRequired();
            entity.Property(o => o.UnitPrice).HasPrecision(10, 2);
            entity.Property(o => o.TotalAmount).HasPrecision(10, 2);
            entity.Property(o => o.Status).HasMaxLength(40).IsRequired();
            entity.Property(o => o.CorrelationId).HasMaxLength(64).IsRequired();
            entity.Property(o => o.TraceId).HasMaxLength(64);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.Property(o => o.EventType).HasMaxLength(100).IsRequired();
            entity.Property(o => o.Payload).IsRequired();
            entity.Property(o => o.CorrelationId).HasMaxLength(64).IsRequired();
            entity.HasIndex(o => o.PublishedAtUtc); // the dispatcher's poll query filters on this
        });
    }
}

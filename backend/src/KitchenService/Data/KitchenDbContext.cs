using KitchenService.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace KitchenService.Data;

public class KitchenDbContext(DbContextOptions<KitchenDbContext> options) : DbContext(options)
{
    public DbSet<KitchenTicket> KitchenTickets => Set<KitchenTicket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<KitchenTicket>(entity =>
        {
            entity.HasIndex(t => t.OrderId).IsUnique();
            entity.Property(t => t.CustomerName).HasMaxLength(100).IsRequired();
            entity.Property(t => t.ItemName).HasMaxLength(120).IsRequired();
            entity.Property(t => t.Status).HasMaxLength(40).IsRequired();
            entity.Property(t => t.CorrelationId).HasMaxLength(64).IsRequired();
        });
    }
}

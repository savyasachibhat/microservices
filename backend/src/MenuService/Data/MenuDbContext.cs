using MenuService.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace MenuService.Data;

public class MenuDbContext(DbContextOptions<MenuDbContext> options) : DbContext(options)
{
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MenuItem>(entity =>
        {
            entity.Property(m => m.Name).HasMaxLength(120).IsRequired();
            entity.Property(m => m.Category).HasMaxLength(60).IsRequired();
            entity.Property(m => m.Description).HasMaxLength(300);
            entity.Property(m => m.Price).HasPrecision(10, 2);
        });
    }
}

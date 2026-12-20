using Microsoft.EntityFrameworkCore;

namespace InventoryService.Infrastructure.Data;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    public DbSet<InventoryEntity> InventoryItems => Set<InventoryEntity>();
    public DbSet<StockReservationEntity> StockReservations => Set<StockReservationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InventoryEntity>(entity =>
        {
            entity.ToTable("InventoryItems");
            entity.HasKey(i => i.ProductId);
        });
        modelBuilder.Entity<StockReservationEntity>(entity =>
        {
            entity.ToTable("StockReservations");
            entity.HasKey(r => r.Id);
            entity.HasIndex(r => new { r.OrderId, r.ProductId });
        });
    }
}

public sealed class InventoryEntity
{
    public Guid ProductId { get; set; }
    public int QuantityAvailable { get; set; }
    public int QuantityReserved { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class StockReservationEntity
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
    public string Status { get; set; } = "Reserved";
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

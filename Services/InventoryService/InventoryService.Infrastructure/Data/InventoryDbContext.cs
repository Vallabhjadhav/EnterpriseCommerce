using Microsoft.EntityFrameworkCore;
using EnterpriseCommerce.Messaging;

namespace InventoryService.Infrastructure.Data;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    public DbSet<InventoryEntity> InventoryItems => Set<InventoryEntity>();
    public DbSet<StockReservationEntity> StockReservations => Set<StockReservationEntity>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InventoryEntity>(entity =>
        {
            entity.ToTable("InventoryItems");
            entity.HasKey(i => i.ProductId);
            entity.Property(i => i.RowVersion).IsRowVersion();
        });
        modelBuilder.Entity<StockReservationEntity>(entity =>
        {
            entity.ToTable("StockReservations");
            entity.HasKey(r => r.Id);
            entity.HasIndex(r => new { r.OrderId, r.ProductId }).IsUnique();
        });
        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("OutboxMessages");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EventType).HasMaxLength(200).IsRequired();
            entity.Property(x => x.PayloadJson).IsRequired();
            entity.HasIndex(x => new { x.PublishedAtUtc, x.NextAttemptAtUtc });
        });
        modelBuilder.Entity<InboxMessage>(entity =>
        {
            entity.ToTable("InboxMessages");
            entity.HasKey(x => new { x.EventId, x.ConsumerName });
            entity.Property(x => x.ConsumerName).HasMaxLength(200).IsRequired();
        });
    }
}

public sealed class InventoryEntity
{
    public Guid ProductId { get; set; }
    public int QuantityAvailable { get; set; }
    public int QuantityReserved { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public byte[] RowVersion { get; set; } = [];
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

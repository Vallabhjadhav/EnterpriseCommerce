using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace InventoryService.Infrastructure.Data;

public sealed class InventoryDbContextFactory : IDesignTimeDbContextFactory<InventoryDbContext>
{
    public InventoryDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__InventoryDb")
            ?? "Server=localhost\\SQLEXPRESS;Database=InventoryDB;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;";
        var options = new DbContextOptionsBuilder<InventoryDbContext>().UseSqlServer(connectionString).Options;
        return new InventoryDbContext(options);
    }
}

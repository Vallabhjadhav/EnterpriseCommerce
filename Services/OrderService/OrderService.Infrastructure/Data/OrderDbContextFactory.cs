using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace OrderService.Infrastructure.Data;

public sealed class OrderDbContextFactory : IDesignTimeDbContextFactory<OrderDbContext>
{
    public OrderDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__OrderDb")
            ?? "Server=localhost\\SQLEXPRESS;Database=OrderDB;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;";
        var options = new DbContextOptionsBuilder<OrderDbContext>().UseSqlServer(connectionString).Options;
        return new OrderDbContext(options);
    }
}

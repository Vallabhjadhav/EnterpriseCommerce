using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace IdentityService.Infrastructure.Data;

public sealed class IdentityDbContextFactory : IDesignTimeDbContextFactory<EnterpriseIdentityDbContext>
{
    public EnterpriseIdentityDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__IdentityDb")
            ?? "Server=localhost\\SQLEXPRESS;Database=IdentityDB;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;";
        var options = new DbContextOptionsBuilder<EnterpriseIdentityDbContext>().UseSqlServer(connectionString).Options;
        return new EnterpriseIdentityDbContext(options);
    }
}

using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace IdentityService.Infrastructure.Data;

public sealed class EnterpriseIdentityDbContext(DbContextOptions<EnterpriseIdentityDbContext> options)
    : IdentityDbContext<IdentityUser>(options);

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using IdentityService.Infrastructure.Data;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
var identityDb = builder.Configuration.GetConnectionString("IdentityDb");
if (!string.IsNullOrWhiteSpace(identityDb) && !identityDb.Contains("<SET_SECURELY>"))
{
    builder.Services.AddDbContext<EnterpriseIdentityDbContext>(options => options.UseSqlServer(identityDb));
    builder.Services.AddIdentityCore<IdentityUser>()
        .AddRoles<IdentityRole>()
        .AddEntityFrameworkStores<EnterpriseIdentityDbContext>()
        .AddDefaultTokenProviders();
}
var corsOrigins = builder.Configuration["CorsOrigins"]?
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    ?? ["http://localhost:4200"];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod()));
var authority = builder.Configuration["Authentication:Authority"] ?? "https://localhost:7101";
var audience = builder.Configuration["Authentication:Audience"] ?? "enterprisecommerce-api";
var signingKey = builder.Configuration["Authentication:SigningKey"] ?? "development-only-signing-key-change-in-production";
var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.RequireHttpsMetadata = false;
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = authority.TrimEnd('/'),
        ValidateAudience = true,
        ValidAudience = audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = key,
        ValidateLifetime = true,
        NameClaimType = "sub",
        RoleClaimType = "role"
    };
});
builder.Services.AddAuthorization();

var app = builder.Build();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<EnterpriseIdentityDbContext>();
    await db.Database.MigrateAsync();
}

var users = new Dictionary<string, UserRecord>(StringComparer.OrdinalIgnoreCase)
{
    ["admin@enterprisecommerce.local"] = new("admin-001", "admin@enterprisecommerce.local", "Admin123!", ["Admin"]),
    ["customer@enterprisecommerce.local"] = new("customer-001", "customer@enterprisecommerce.local", "Customer123!", ["Customer"]),
    ["seller@enterprisecommerce.local"] = new("seller-001", "seller@enterprisecommerce.local", "Seller123!", ["Seller"])
};

app.MapGet("/.well-known/openid-configuration", () => Results.Ok(new
{
    issuer = authority.TrimEnd('/'),
    authorization_endpoint = $"{authority}/connect/authorize",
    token_endpoint = $"{authority}/connect/token",
    end_session_endpoint = $"{authority}/connect/logout",
    response_types_supported = new[] { "code" },
    subject_types_supported = new[] { "public" },
    id_token_signing_alg_values_supported = new[] { "HS256" },
    code_challenge_methods_supported = new[] { "S256" },
    scopes_supported = new[] { "openid", "profile", "email", "enterprisecommerce.api" }
}));

app.MapPost("/api/auth/register", (RegisterRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.Email) || request.Password.Length < 8 || request.Password != request.ConfirmPassword)
        return Results.BadRequest(new { detail = "Invalid registration data." });
    if (users.ContainsKey(request.Email)) return Results.Conflict(new { detail = "User already exists." });
    var user = new UserRecord($"user-{Guid.NewGuid()}", request.Email.Trim(), request.Password, ["Customer"]);
    users[user.Email] = user;
    return Results.Ok(new { user.Id, user.Email, roles = user.Roles });
});

app.MapPost("/api/auth/login", (LoginRequest request) =>
{
    if (!users.TryGetValue(request.Email, out var user) || user.Password != request.Password)
        return Results.Unauthorized();
    var claims = new List<Claim>
    {
        new("sub", user.Id),
        new("email", user.Email),
        new("preferred_username", user.Email)
    };
    claims.AddRange(user.Roles.Select(role => new Claim("role", role)));
    var token = new JwtSecurityToken(
        issuer: authority.TrimEnd('/'),
        audience: audience,
        claims: claims,
        expires: DateTime.UtcNow.AddMinutes(15),
        signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
    var accessToken = new JwtSecurityTokenHandler().WriteToken(token);
    return Results.Ok(new { accessToken, expiresAt = token.ValidTo, user = new { user.Id, user.Email, roles = user.Roles } });
});

app.MapPost("/connect/token", (LoginRequest request) =>
{
    if (!users.TryGetValue(request.Email, out var user) || user.Password != request.Password)
        return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
    var claims = new List<Claim> { new("sub", user.Id), new("email", user.Email) };
    claims.AddRange(user.Roles.Select(role => new Claim("role", role)));
    var token = new JwtSecurityToken(authority.TrimEnd('/'), audience, claims, expires: DateTime.UtcNow.AddMinutes(15),
        signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
    return Results.Ok(new
    {
        access_token = new JwtSecurityTokenHandler().WriteToken(token),
        token_type = "Bearer",
        expires_in = 900,
        scope = "openid profile email enterprisecommerce.api"
    });
});

app.MapGet("/api/auth/me", (ClaimsPrincipal principal) =>
{
    var sub = principal.FindFirstValue("sub");
    if (string.IsNullOrEmpty(sub)) return Results.Unauthorized();
    var user = users.Values.FirstOrDefault(u => u.Id == sub);
    return user is null ? Results.Unauthorized() : Results.Ok(new { user.Id, user.Email, roles = user.Roles });
}).RequireAuthorization();

app.MapPost("/api/auth/admin/assign-role", (AssignRoleRequest request) =>
{
    if (!users.TryGetValue(request.Email, out var existing)) return Results.NotFound();
    users[request.Email] = existing with { Roles = [.. existing.Roles.Append(request.Role).Distinct()] };
    return Results.Ok(new { existing.Email, roles = users[request.Email].Roles });
}).RequireAuthorization(p => p.RequireRole("Admin"));

if (app.Environment.IsDevelopment())
{
    app.MapPost("/api/auth/seed-test-users", async (HttpRequest request, IServiceProvider services) =>
    {
        var configuredSeedKey = app.Configuration["SeedKey"] ?? "";
        if (!request.Headers.TryGetValue("X-Seed-Key", out var suppliedSeedKey) ||
            suppliedSeedKey.ToString() != configuredSeedKey)
            return Results.Unauthorized();

        var userManager = services.GetService<UserManager<IdentityUser>>();
        var roleManager = services.GetService<RoleManager<IdentityRole>>();
        if (userManager is null || roleManager is null)
            return Results.Problem("IdentityDb is not configured. Set ConnectionStrings__IdentityDb and apply migrations.", statusCode: 503);

        foreach (var roleName in new[] { "Admin", "Seller", "Customer" })
        {
            if (!await roleManager.RoleExistsAsync(roleName))
                await roleManager.CreateAsync(new IdentityRole(roleName));
        }

        var seededUsers = new[]
        {
            new { Email = "admin@enterprisecommerce.local", Password = "Admin123!", Roles = new[] { "Admin" } },
            new { Email = "seller@enterprisecommerce.local", Password = "Seller123!", Roles = new[] { "Seller" } },
            new { Email = "customer@enterprisecommerce.local", Password = "Customer123!", Roles = new[] { "Customer" } }
        };

        foreach (var seeded in seededUsers)
        {
            var user = await userManager.FindByEmailAsync(seeded.Email);
            if (user is null)
            {
                user = new IdentityUser
                {
                    Id = Guid.NewGuid().ToString(),
                    UserName = seeded.Email,
                    Email = seeded.Email,
                    EmailConfirmed = true
                };
                var created = await userManager.CreateAsync(user, seeded.Password);
                if (!created.Succeeded)
                    return Results.BadRequest(created.Errors.Select(e => e.Description));
            }

            foreach (var roleName in seeded.Roles)
            {
                if (!await userManager.IsInRoleAsync(user, roleName))
                    await userManager.AddToRoleAsync(user, roleName);
            }
        }

        return Results.Ok(new { message = "Seeded Admin, Seller, and Customer users.", emailPasswords = seededUsers.Select(u => new { u.Email, u.Password, u.Roles }) });
    });
}

if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.Run();

public record RegisterRequest(string Email, string Password, string ConfirmPassword);
public record LoginRequest(string Email, string Password);
public record AssignRoleRequest(string Email, string Role);
public record UserRecord(string Id, string Email, string Password, string[] Roles);

using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ProductService.Infrastructure.Data;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
var productDb = builder.Configuration.GetConnectionString("ProductDb");
if (!string.IsNullOrWhiteSpace(productDb) && !productDb.Contains("<SET_SECURELY>"))
{
    builder.Services.AddDbContext<ProductDbContext>(options => options.UseSqlServer(productDb));
}
var corsOrigins = builder.Configuration["CorsOrigins"]?
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    ?? ["http://localhost:4200"];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod()));
var authority = builder.Configuration["Authentication:Authority"] ?? "https://localhost:7101/";
var audience = builder.Configuration["Authentication:Audience"] ?? "enterprisecommerce-api";
var signingKey = builder.Configuration["Authentication:SigningKey"] ?? "development-only-signing-key-change-in-production";
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.RequireHttpsMetadata = false;
    o.Authority = authority;
    o.Audience = audience;
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = authority.TrimEnd('/'),
        ValidateAudience = true,
        ValidAudience = audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(signingKey)),
        ValidateLifetime = true,
        NameClaimType = "sub",
        RoleClaimType = "role"
    };
});
builder.Services.AddAuthorization(o =>
{
    o.AddPolicy("AdminOrSeller", p => p.RequireAuthenticatedUser().RequireRole("Admin", "Seller"));
    o.AddPolicy("Customer", p => p.RequireAuthenticatedUser().RequireRole("Customer", "Admin"));
});

var app = builder.Build();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

var products = new List<Product>
{
    new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Laptop", "Electronics", 65000m, 20, true),
    new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Headphones", "Electronics", 2500m, 50, true),
    new(Guid.Parse("33333333-3333-3333-3333-333333333333"), "Keyboard", "Electronics", 1800m, 35, true)
};

app.MapGet("/api/products", (
    int pageNumber = 1,
    int pageSize = 20,
    string? search = null,
    string? category = null,
    bool? isActive = null,
    decimal? minPrice = null,
    decimal? maxPrice = null,
    string? sortBy = null,
    string? sortOrder = null) =>
{
    var query = products.AsEnumerable();
    if (!string.IsNullOrWhiteSpace(search)) query = query.Where(p => p.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
    if (!string.IsNullOrWhiteSpace(category)) query = query.Where(p => p.Category.Equals(category, StringComparison.OrdinalIgnoreCase));
    if (isActive.HasValue) query = query.Where(p => p.IsActive == isActive.Value);
    if (minPrice.HasValue) query = query.Where(p => p.Price >= minPrice.Value);
    if (maxPrice.HasValue) query = query.Where(p => p.Price <= maxPrice.Value);

    var descending = string.Equals(sortOrder, "desc", StringComparison.OrdinalIgnoreCase);
    query = string.Equals(sortBy, "price", StringComparison.OrdinalIgnoreCase)
        ? (descending ? query.OrderByDescending(p => p.Price) : query.OrderBy(p => p.Price))
        : string.Equals(sortBy, "name", StringComparison.OrdinalIgnoreCase)
            ? (descending ? query.OrderByDescending(p => p.Name) : query.OrderBy(p => p.Name))
            : query.OrderBy(p => p.Name);

    pageNumber = Math.Max(1, pageNumber);
    pageSize = Math.Clamp(pageSize, 1, 100);
    var total = query.Count();
    var items = query.Skip((pageNumber - 1) * pageSize).Take(pageSize).ToList();
    return Results.Ok(new { items, total, pageNumber, pageSize });
}).AllowAnonymous();
app.MapGet("/api/products/{id:guid}", (Guid id) => products.FirstOrDefault(p => p.Id == id) is { } p ? Results.Ok(p) : Results.NotFound()).AllowAnonymous();
app.MapPost("/api/products", (Product p) => { p = p with { Id = p.Id == Guid.Empty ? Guid.NewGuid() : p.Id }; products.Add(p); return Results.Created($"/api/products/{p.Id}", p); }).RequireAuthorization("AdminOrSeller");
app.MapPut("/api/products/{id:guid}", (Guid id, Product update) => {
    var index = products.FindIndex(p => p.Id == id);
    if (index < 0) return Results.NotFound();
    products[index] = update with { Id = id };
    return Results.Ok(products[index]);
}).RequireAuthorization("AdminOrSeller");
app.MapDelete("/api/products/{id:guid}", (Guid id) => products.RemoveAll(p => p.Id == id) == 1 ? Results.NoContent() : Results.NotFound()).RequireAuthorization("AdminOrSeller");

if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.Run();

public record Product(Guid Id, string Name, string Category, decimal Price, int Stock, bool IsActive);

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using InventoryService.Infrastructure.Data;
using EnterpriseCommerce.Messaging;
using RabbitMQ.Client;
using InventoryService.API.Workers;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
var inventoryDb = builder.Configuration.GetConnectionString("InventoryDb");
if (!string.IsNullOrWhiteSpace(inventoryDb) && !inventoryDb.Contains("<SET_SECURELY>"))
{
    builder.Services.AddDbContext<InventoryDbContext>(options => options.UseSqlServer(inventoryDb));
}
var reliableWorkflowEnabled = builder.Configuration.GetSection("ReliableWorkflow").GetValue<bool>("Enabled");
if (reliableWorkflowEnabled)
{
    var rabbitMq = builder.Configuration.GetSection("RabbitMq");
    var rabbitConnection = await new ConnectionFactory
    {
        HostName = rabbitMq["HostName"] ?? "localhost",
        Port = int.TryParse(rabbitMq["Port"], out var port) ? port : 5672,
        VirtualHost = rabbitMq["VirtualHost"] ?? "/",
        UserName = rabbitMq["UserName"] ?? "ecdev",
        Password = rabbitMq["Password"] ?? string.Empty
    }.CreateConnectionAsync();
    builder.Services.AddSingleton(rabbitConnection);
    builder.Services.AddSingleton<RabbitMqPublisher>();
    builder.Services.AddHostedService<InventoryOutboxDispatcher>();
    builder.Services.AddHostedService<OrderPlacedConsumer>();
    builder.Services.AddHostedService<CancellationConsumer>();
}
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
});

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
    await db.Database.MigrateAsync();

    var seed = new[]
    {
        (Guid.Parse("11111111-1111-1111-1111-111111111111"), 20),
        (Guid.Parse("22222222-2222-2222-2222-222222222222"), 50),
        (Guid.Parse("33333333-3333-3333-3333-333333333333"), 35)
    };
    foreach (var (productId, available) in seed)
    {
        if (!await db.InventoryItems.AnyAsync(x => x.ProductId == productId))
        {
            db.InventoryItems.Add(new InventoryEntity
            {
                ProductId = productId,
                QuantityAvailable = available,
                QuantityReserved = 0
            });
        }
    }
    await db.SaveChangesAsync();
}

bool HasInternalKey(HttpRequest req, IConfiguration config)
{
    var configured = config["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production";
    return !string.IsNullOrWhiteSpace(configured) && req.Headers.TryGetValue("X-Internal-Api-Key", out var key) && key.ToString() == configured;
}

app.MapPost("/internal/inventory/reservations", async (HttpRequest req, ReserveRequest request, InventoryDbContext db, CancellationToken ct) =>
{
    if (!HasInternalKey(req, builder.Configuration)) return Results.Unauthorized();
    await using var transaction = await db.Database.BeginTransactionAsync(ct);
    var existing = await db.StockReservations.FirstOrDefaultAsync(
        x => x.OrderId == request.OrderId && x.ProductId == request.ProductId, ct);
    if (existing is not null)
        return Results.Ok(new Reservation(existing.Id, existing.OrderId, existing.ProductId, existing.Quantity, existing.Status));

    var item = await db.InventoryItems.FirstOrDefaultAsync(x => x.ProductId == request.ProductId, ct);
    if (item is null || item.QuantityAvailable < request.Quantity)
        return Results.Conflict(new { message = "Insufficient stock" });

    item.QuantityAvailable -= request.Quantity;
    item.QuantityReserved += request.Quantity;
    item.UpdatedAt = DateTime.UtcNow;
    var reservation = new StockReservationEntity
    {
        Id = Guid.NewGuid(),
        OrderId = request.OrderId,
        ProductId = request.ProductId,
        Quantity = request.Quantity,
        Status = "Reserved",
        ExpiresAt = DateTime.UtcNow.AddMinutes(request.ReservationMinutes)
    };
    db.StockReservations.Add(reservation);
    await db.SaveChangesAsync(ct);
    await transaction.CommitAsync(ct);
    return Results.Ok(new Reservation(reservation.Id, reservation.OrderId, reservation.ProductId, reservation.Quantity, reservation.Status));
});
app.MapGet("/internal/inventory/reservations/{id:guid}", async (HttpRequest req, Guid id, InventoryDbContext db, CancellationToken ct) =>
{
    if (!HasInternalKey(req, builder.Configuration)) return Results.Unauthorized();
    var r = await db.StockReservations.FirstOrDefaultAsync(x => x.Id == id, ct);
    return r is null
        ? Results.NotFound()
        : Results.Ok(new Reservation(r.Id, r.OrderId, r.ProductId, r.Quantity, r.Status));
});
app.MapGet("/internal/inventory/orders/{orderId:guid}/reservations", async (HttpRequest req, Guid orderId, InventoryDbContext db, CancellationToken ct) =>
{
    if (!HasInternalKey(req, builder.Configuration)) return Results.Unauthorized();
    var reservations = await db.StockReservations
        .Where(x => x.OrderId == orderId)
        .Select(x => new Reservation(x.Id, x.OrderId, x.ProductId, x.Quantity, x.Status))
        .ToListAsync(ct);
    return Results.Ok(reservations);
});
app.MapPost("/internal/inventory/reservations/{id:guid}/release", async (HttpRequest req, Guid id, InventoryDbContext db, CancellationToken ct) =>
{
    if (!HasInternalKey(req, builder.Configuration)) return Results.Unauthorized();
    await using var transaction = await db.Database.BeginTransactionAsync(ct);
    var reservation = await db.StockReservations.FirstOrDefaultAsync(x => x.Id == id, ct);
    if (reservation is null) return Results.NotFound();
    if (reservation.Status == "Released")
        return Results.Ok(new Reservation(reservation.Id, reservation.OrderId, reservation.ProductId, reservation.Quantity, reservation.Status));

    var item = await db.InventoryItems.FirstOrDefaultAsync(x => x.ProductId == reservation.ProductId, ct);
    if (item is not null)
    {
        item.QuantityAvailable += reservation.Quantity;
        item.QuantityReserved = Math.Max(0, item.QuantityReserved - reservation.Quantity);
        item.UpdatedAt = DateTime.UtcNow;
    }
    reservation.Status = "Released";
    await db.SaveChangesAsync(ct);
    await transaction.CommitAsync(ct);
    return Results.Ok(new Reservation(reservation.Id, reservation.OrderId, reservation.ProductId, reservation.Quantity, reservation.Status));
});
app.MapGet("/api/inventory", async (InventoryDbContext db, CancellationToken ct) =>
    Results.Ok(await db.InventoryItems.Select(x => new
    {
        productId = x.ProductId,
        available = x.QuantityAvailable,
        reserved = x.QuantityReserved
    }).ToListAsync(ct))).RequireAuthorization();
app.MapGet("/api/inventory/availability", async (InventoryDbContext db, CancellationToken ct) =>
    Results.Ok(await db.InventoryItems.Select(x => new
    {
        productId = x.ProductId,
        available = x.QuantityAvailable,
        reserved = x.QuantityReserved
    }).ToListAsync(ct))).AllowAnonymous();
app.MapGet("/api/inventory/availability/{productId:guid}", async (Guid productId, InventoryDbContext db, CancellationToken ct) =>
{
    var item = await db.InventoryItems.FirstOrDefaultAsync(x => x.ProductId == productId, ct);
    return item is null
        ? Results.NotFound()
        : Results.Ok(new { productId, available = item.QuantityAvailable, reserved = item.QuantityReserved });
}).AllowAnonymous();
app.MapPut("/api/inventory/availability/{productId:guid}", async (Guid productId, SetAvailabilityRequest request, InventoryDbContext db, CancellationToken ct) =>
{
    if (request.Available < 0) return Results.BadRequest(new { detail = "Available quantity cannot be negative." });
    var item = await db.InventoryItems.FirstOrDefaultAsync(x => x.ProductId == productId, ct);
    if (item is null)
    {
        item = new InventoryEntity { ProductId = productId, QuantityAvailable = request.Available };
        db.InventoryItems.Add(item);
    }
    else
    {
        item.QuantityAvailable = request.Available;
        item.UpdatedAt = DateTime.UtcNow;
    }
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { productId, available = item.QuantityAvailable, reserved = item.QuantityReserved });
}).RequireAuthorization("AdminOrSeller");
app.MapDelete("/api/inventory/availability/{productId:guid}", async (Guid productId, InventoryDbContext db, CancellationToken ct) =>
{
    var item = await db.InventoryItems.FirstOrDefaultAsync(x => x.ProductId == productId, ct);
    if (item is null) return Results.NotFound();
    if (item.QuantityReserved > 0)
        return Results.Conflict(new { detail = "Cannot remove inventory while reservations exist." });
    db.InventoryItems.Remove(item);
    await db.SaveChangesAsync(ct);
    return Results.NoContent();
}).RequireAuthorization("AdminOrSeller");

if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.Run();

public record InventoryItem(int Available, int Reserved);
public record ReserveRequest(Guid OrderId, Guid ProductId, int Quantity, int ReservationMinutes = 15);
public record Reservation(Guid Id, Guid OrderId, Guid ProductId, int Quantity, string Status);
public record SetAvailabilityRequest(int Available);

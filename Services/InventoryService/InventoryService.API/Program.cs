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

var inventory = new Dictionary<Guid, InventoryItem>();
inventory[Guid.Parse("11111111-1111-1111-1111-111111111111")] = new(20, 0);
inventory[Guid.Parse("22222222-2222-2222-2222-222222222222")] = new(50, 0);
inventory[Guid.Parse("33333333-3333-3333-3333-333333333333")] = new(35, 0);
var reservations = new Dictionary<Guid, Reservation>();

bool HasInternalKey(HttpRequest req, IConfiguration config)
{
    var configured = config["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production";
    return !string.IsNullOrWhiteSpace(configured) && req.Headers.TryGetValue("X-Internal-Api-Key", out var key) && key.ToString() == configured;
}

app.MapPost("/internal/inventory/reservations", (HttpRequest req, ReserveRequest request) =>
{
    if (!HasInternalKey(req, builder.Configuration)) return Results.Unauthorized();
    if (!inventory.TryGetValue(request.ProductId, out var item) || item.Available < request.Quantity) return Results.Conflict(new { message = "Insufficient stock" });
    var existing = reservations.Values.FirstOrDefault(r => r.OrderId == request.OrderId && r.ProductId == request.ProductId);
    if (existing is not null) return Results.Ok(existing);
    inventory[request.ProductId] = item with { Available = item.Available - request.Quantity, Reserved = item.Reserved + request.Quantity };
    var reservation = new Reservation(Guid.NewGuid(), request.OrderId, request.ProductId, request.Quantity, "Reserved");
    reservations[reservation.Id] = reservation;
    return Results.Ok(reservation);
});
app.MapGet("/internal/inventory/reservations/{id:guid}", (HttpRequest req, Guid id) =>
    HasInternalKey(req, builder.Configuration) ? (reservations.TryGetValue(id, out var r) ? Results.Ok(r) : Results.NotFound()) : Results.Unauthorized());
app.MapPost("/internal/inventory/reservations/{id:guid}/release", (HttpRequest req, Guid id) =>
{
    if (!HasInternalKey(req, builder.Configuration)) return Results.Unauthorized();
    if (!reservations.TryGetValue(id, out var reservation) || reservation.Status == "Released") return Results.Ok(reservation);
    if (inventory.TryGetValue(reservation.ProductId, out var item))
        inventory[reservation.ProductId] = item with { Available = item.Available + reservation.Quantity, Reserved = Math.Max(0, item.Reserved - reservation.Quantity) };
    var released = reservation with { Status = "Released" };
    reservations[id] = released;
    return Results.Ok(released);
});
app.MapGet("/api/inventory", () => Results.Ok(inventory.Select(x => new { productId = x.Key, available = x.Value.Available, reserved = x.Value.Reserved }))).RequireAuthorization();
app.MapGet("/api/inventory/availability", () => Results.Ok(inventory.Select(x => new { productId = x.Key, available = x.Value.Available, reserved = x.Value.Reserved }))).AllowAnonymous();
app.MapGet("/api/inventory/availability/{productId:guid}", (Guid productId) =>
    inventory.TryGetValue(productId, out var item)
        ? Results.Ok(new { productId, available = item.Available, reserved = item.Reserved })
        : Results.NotFound()).AllowAnonymous();
app.MapPut("/api/inventory/availability/{productId:guid}", (Guid productId, SetAvailabilityRequest request) =>
{
    if (request.Available < 0) return Results.BadRequest(new { detail = "Available quantity cannot be negative." });
    if (!inventory.TryGetValue(productId, out var item))
        inventory[productId] = new InventoryItem(request.Available, 0);
    else
        inventory[productId] = item with { Available = request.Available };
    var updated = inventory[productId];
    return Results.Ok(new { productId, available = updated.Available, reserved = updated.Reserved });
}).RequireAuthorization("AdminOrSeller");
app.MapDelete("/api/inventory/availability/{productId:guid}", (Guid productId) =>
{
    if (inventory.TryGetValue(productId, out var item) && item.Reserved > 0)
        return Results.Conflict(new { detail = "Cannot remove inventory while reservations exist." });
    return inventory.Remove(productId)
        ? Results.NoContent()
        : Results.NotFound();
}).RequireAuthorization("AdminOrSeller");

if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.Run();

public record InventoryItem(int Available, int Reserved);
public record ReserveRequest(Guid OrderId, Guid ProductId, int Quantity, int ReservationMinutes = 15);
public record Reservation(Guid Id, Guid OrderId, Guid ProductId, int Quantity, string Status);
public record SetAvailabilityRequest(int Available);

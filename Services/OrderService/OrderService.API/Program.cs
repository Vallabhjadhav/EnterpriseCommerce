using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OrderService.Infrastructure.Data;
using EnterpriseCommerce.Messaging;
using RabbitMQ.Client;
using OrderService.API.Workers;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
var orderDb = builder.Configuration.GetConnectionString("OrderDb");
if (!string.IsNullOrWhiteSpace(orderDb) && !orderDb.Contains("<SET_SECURELY>"))
{
    builder.Services.AddDbContext<OrderDbContext>(options => options.UseSqlServer(orderDb));
}
var reliableWorkflowEnabled = builder.Configuration.GetValue<bool>("ReliableWorkflow:Enabled");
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
    builder.Services.AddHostedService<OrderOutboxDispatcher>();
}
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("ProductService", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Services:ProductService"] ?? "https://localhost:7201");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
});
builder.Services.AddHttpClient("InventoryService", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Services:InventoryService"] ?? "https://localhost:7301");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
});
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
    o.AddPolicy("Admin", p => p.RequireAuthenticatedUser().RequireRole("Admin"));
});

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
var orders = new List<OrderRecord>();

string Subject(ClaimsPrincipal principal) => principal.FindFirstValue("sub") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

app.MapPost("/api/orders", async (HttpContext context, CreateOrderRequest request, IHttpClientFactory httpFactory) =>
{
    var sub = Subject(context.User);
    if (string.IsNullOrWhiteSpace(sub)) return Results.Unauthorized();
    if (request.Items.Count == 0) return Results.BadRequest(new { detail = "At least one item is required." });
    var orderId = Guid.NewGuid();
    var items = new List<OrderItem>();
    var productClient = httpFactory.CreateClient("ProductService");
    var inventoryClient = httpFactory.CreateClient("InventoryService");
    foreach (var requestedItem in request.Items)
    {
        if (requestedItem.Quantity < 1) return Results.BadRequest(new { detail = "Quantity must be at least 1." });
        var product = await productClient.GetFromJsonAsync<ProductView>($"/api/products/{requestedItem.ProductId}");
        if (product is null || !product.IsActive) return Results.BadRequest(new { detail = "Product is unavailable." });

        using var reserveRequest = new HttpRequestMessage(HttpMethod.Post, "/internal/inventory/reservations")
        {
            Content = JsonContent.Create(new InventoryReserveRequest(orderId, requestedItem.ProductId, requestedItem.Quantity, 15))
        };
        reserveRequest.Headers.Add("X-Internal-Api-Key", builder.Configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production");
        var reserveResponse = await inventoryClient.SendAsync(reserveRequest);
        if (reserveResponse.StatusCode == System.Net.HttpStatusCode.Conflict)
            return Results.Conflict(new { detail = "Insufficient inventory for one or more items." });
        if (!reserveResponse.IsSuccessStatusCode)
            return Results.StatusCode(503);
        var reservation = await reserveResponse.Content.ReadFromJsonAsync<InventoryReservation>();
        if (reservation is null) return Results.StatusCode(503);

        var total = product.Price * requestedItem.Quantity;
        items.Add(new OrderItem(requestedItem.ProductId, product.Name, product.Price, requestedItem.Quantity, total, reservation.Id));
    }

    var order = new OrderRecord(orderId, $"ORD-{DateTime.UtcNow:yyyyMMdd}-{orderId.ToString()[..8].ToUpper()}", sub, "InventoryReserved", items.Sum(i => i.TotalPrice), DateTime.UtcNow, items, new List<OrderHistory>());
    orders.Add(order);
    return Results.Ok(order);
}).RequireAuthorization();

app.MapGet("/api/orders", (HttpContext context) =>
{
    var sub = Subject(context.User);
    return Results.Ok(orders.Where(o => o.CustomerId == sub));
}).RequireAuthorization();
app.MapGet("/api/orders/{id:guid}", (HttpContext context, Guid id) =>
{
    var sub = Subject(context.User);
    var order = orders.FirstOrDefault(o => o.Id == id);
    if (order is null) return Results.NotFound();
    if (!context.User.IsInRole("Admin") && order.CustomerId != sub) return Results.Forbid();
    return Results.Ok(order);
}).RequireAuthorization();
app.MapPost("/api/orders/{id:guid}/cancel", async (HttpContext context, Guid id, IHttpClientFactory httpFactory) =>
{
    var sub = Subject(context.User);
    var index = orders.FindIndex(o => o.Id == id);
    if (index < 0) return Results.NotFound();
    var order = orders[index];
    if (!context.User.IsInRole("Admin") && order.CustomerId != sub) return Results.Forbid();
    if (order.Status == "Cancelled") return Results.Ok(order);
    if (order.Status != "InventoryReserved") return Results.Conflict(new { detail = "This order cannot be cancelled." });
    var inventoryClient = httpFactory.CreateClient("InventoryService");
    foreach (var item in order.Items)
    {
        if (!item.ReservationId.HasValue) return Results.Conflict(new { detail = "Reservation information is incomplete." });
        using var releaseRequest = new HttpRequestMessage(HttpMethod.Post, $"/internal/inventory/reservations/{item.ReservationId}/release");
        releaseRequest.Headers.Add("X-Internal-Api-Key", builder.Configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production");
        var releaseResponse = await inventoryClient.SendAsync(releaseRequest);
        if (!releaseResponse.IsSuccessStatusCode) return Results.StatusCode(503);
    }

    var updated = order with
    {
        Status = "Cancelled",
        History = [.. order.History, new OrderHistory("InventoryReserved", "Cancelled", "Customer cancelled order", DateTime.UtcNow)]
    };
    orders[index] = updated;
    return Results.Ok(updated);
}).RequireAuthorization();
app.MapGet("/api/orders/{id:guid}/history", (HttpContext context, Guid id) =>
{
    var sub = Subject(context.User);
    var order = orders.FirstOrDefault(o => o.Id == id);
    if (order is null) return Results.NotFound();
    if (!context.User.IsInRole("Admin") && order.CustomerId != sub) return Results.Forbid();
    return Results.Ok(order.History);
}).RequireAuthorization();
app.MapGet("/api/orders/admin", () => Results.Ok(orders)).RequireAuthorization("Admin");

if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.Run();

public record CreateOrderItem(Guid ProductId, int Quantity);
public record CreateOrderRequest(List<CreateOrderItem> Items);
public record OrderItem(Guid ProductId, string ProductName, decimal UnitPrice, int Quantity, decimal TotalPrice, Guid? ReservationId = null);
public record OrderHistory(string? PreviousStatus, string NewStatus, string Reason, DateTime ChangedAt);
public record OrderRecord(Guid Id, string OrderNumber, string CustomerId, string Status, decimal TotalAmount, DateTime CreatedAt, List<OrderItem> Items, List<OrderHistory> History);
public record ProductView(Guid Id, string Name, string Category, decimal Price, int Stock, bool IsActive);
public record InventoryReserveRequest(Guid OrderId, Guid ProductId, int Quantity, int ReservationMinutes);
public record InventoryReservation(Guid Id, Guid OrderId, Guid ProductId, int Quantity, string Status);

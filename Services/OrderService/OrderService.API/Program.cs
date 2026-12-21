using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OrderService.Infrastructure.Data;
using EnterpriseCommerce.Messaging;
using RabbitMQ.Client;
using OrderService.API.Workers;
using System.Text.Json;
using EnterpriseCommerce.Contracts;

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
    builder.Services.AddHostedService<InventoryOutcomeConsumer>();
    builder.Services.AddHostedService<OrderReconciliationWorker>();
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
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
    await db.Database.MigrateAsync();
}

string Subject(ClaimsPrincipal principal) => principal.FindFirstValue("sub") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

app.MapPost("/api/orders", async (HttpContext context, CreateOrderRequest request, IHttpClientFactory httpFactory, OrderDbContext db, CancellationToken ct) =>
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
        var total = product.Price * requestedItem.Quantity;
        items.Add(new OrderItem(requestedItem.ProductId, product.Name, product.Price, requestedItem.Quantity, total));
    }

    await using var transaction = await db.Database.BeginTransactionAsync(ct);
    var orderStatus = reliableWorkflowEnabled ? "Pending" : "InventoryReserved";
    var orderEntity = new OrderEntity
    {
        Id = orderId,
        OrderNumber = $"ORD-{DateTime.UtcNow:yyyyMMdd}-{orderId.ToString()[..8].ToUpper()}",
        CustomerId = sub,
        Status = orderStatus,
        TotalAmount = items.Sum(i => i.TotalPrice)
    };
    db.Orders.Add(orderEntity);
    foreach (var item in items)
    {
        db.OrderItems.Add(new OrderItemEntity
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            ProductId = item.ProductId,
            ProductName = item.ProductName,
            UnitPrice = item.UnitPrice,
            Quantity = item.Quantity,
            TotalPrice = item.TotalPrice
        });
    }
    db.OrderStatusHistory.Add(new OrderStatusHistoryEntity
    {
        Id = Guid.NewGuid(),
        OrderId = orderId,
        PreviousStatus = null,
        NewStatus = orderStatus,
        Reason = "Order created"
    });

    if (reliableWorkflowEnabled)
    {
        var evt = new OrderPlacedV1(
            Guid.NewGuid(),
            orderId,
            Guid.TryParse(sub, out var customerId) ? customerId : Guid.Empty,
            items.Select(i => new OrderLineV1(i.ProductId, i.Quantity, i.UnitPrice)).ToArray(),
            DateTimeOffset.UtcNow);
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = evt.EventId,
            EventType = nameof(OrderPlacedV1),
            PayloadJson = JsonSerializer.Serialize(evt)
        });
    }
    else
    {
        foreach (var item in items)
        {
            using var reserveRequest = new HttpRequestMessage(HttpMethod.Post, "/internal/inventory/reservations")
            {
                Content = JsonContent.Create(new InventoryReserveRequest(orderId, item.ProductId, item.Quantity, 15))
            };
            reserveRequest.Headers.Add("X-Internal-Api-Key", builder.Configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production");
            var reserveResponse = await inventoryClient.SendAsync(reserveRequest, ct);
            if (reserveResponse.StatusCode == System.Net.HttpStatusCode.Conflict)
                return Results.Conflict(new { detail = "Insufficient inventory for one or more items." });
            if (!reserveResponse.IsSuccessStatusCode)
                return Results.StatusCode(503);
            var reservation = await reserveResponse.Content.ReadFromJsonAsync<InventoryReservation>(cancellationToken: ct);
            if (reservation is null) return Results.StatusCode(503);

            var itemEntity = db.OrderItems.Local.First(x => x.ProductId == item.ProductId);
            itemEntity.InventoryReservationId = reservation.Id;
        }
    }

    await db.SaveChangesAsync(ct);
    await transaction.CommitAsync(ct);
    var resultItems = await db.OrderItems.Where(x => x.OrderId == orderId).Select(x => new OrderItem(
        x.ProductId, x.ProductName, x.UnitPrice, x.Quantity, x.TotalPrice, x.InventoryReservationId)).ToListAsync(ct);
    var result = new OrderRecord(orderId, orderEntity.OrderNumber, sub, orderEntity.Status,
        orderEntity.TotalAmount, orderEntity.CreatedAt, resultItems, new List<OrderHistory>());
    return reliableWorkflowEnabled
        ? Results.Accepted($"/api/orders/{orderId}", result)
        : Results.Ok(result);
}).RequireAuthorization();

app.MapGet("/api/orders", async (HttpContext context, OrderDbContext db, CancellationToken ct) =>
{
    var sub = Subject(context.User);
    var orders = await db.Orders.Where(o => o.CustomerId == sub).ToListAsync(ct);
    var result = new List<OrderRecord>();
    foreach (var order in orders)
    {
        var items = await db.OrderItems.Where(i => i.OrderId == order.Id).Select(i => new OrderItem(
            i.ProductId, i.ProductName, i.UnitPrice, i.Quantity, i.TotalPrice, i.InventoryReservationId)).ToListAsync(ct);
        var history = await db.OrderStatusHistory.Where(h => h.OrderId == order.Id).OrderBy(h => h.ChangedAt)
            .Select(h => new OrderHistory(h.PreviousStatus, h.NewStatus, h.Reason, h.ChangedAt)).ToListAsync(ct);
        result.Add(new OrderRecord(order.Id, order.OrderNumber, order.CustomerId, order.Status,
            order.TotalAmount, order.CreatedAt, items, history));
    }
    return Results.Ok(result);
}).RequireAuthorization();
app.MapGet("/api/orders/{id:guid}", async (HttpContext context, Guid id, OrderDbContext db, CancellationToken ct) =>
{
    var sub = Subject(context.User);
    var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
    if (order is null) return Results.NotFound();
    if (!context.User.IsInRole("Admin") && order.CustomerId != sub) return Results.Forbid();
    var items = await db.OrderItems.Where(i => i.OrderId == order.Id).Select(i => new OrderItem(
        i.ProductId, i.ProductName, i.UnitPrice, i.Quantity, i.TotalPrice, i.InventoryReservationId)).ToListAsync(ct);
    var history = await db.OrderStatusHistory.Where(h => h.OrderId == order.Id).OrderBy(h => h.ChangedAt)
        .Select(h => new OrderHistory(h.PreviousStatus, h.NewStatus, h.Reason, h.ChangedAt)).ToListAsync(ct);
    return Results.Ok(new OrderRecord(order.Id, order.OrderNumber, order.CustomerId, order.Status,
        order.TotalAmount, order.CreatedAt, items, history));
}).RequireAuthorization();
app.MapPost("/api/orders/{id:guid}/cancel", async (HttpContext context, Guid id, IHttpClientFactory httpFactory, OrderDbContext db, CancellationToken ct) =>
{
    var sub = Subject(context.User);
    var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
    if (order is null) return Results.NotFound();
    if (!context.User.IsInRole("Admin") && order.CustomerId != sub) return Results.Forbid();
    if (order.Status is "Cancelled" or "CancellationPending")
    {
        var currentItems = await db.OrderItems.Where(i => i.OrderId == order.Id).Select(i => new OrderItem(
            i.ProductId, i.ProductName, i.UnitPrice, i.Quantity, i.TotalPrice, i.InventoryReservationId)).ToListAsync(ct);
        var currentHistory = await db.OrderStatusHistory.Where(h => h.OrderId == order.Id).OrderBy(h => h.ChangedAt)
            .Select(h => new OrderHistory(h.PreviousStatus, h.NewStatus, h.Reason ?? "No reason", h.ChangedAt)).ToListAsync(ct);
        return Results.Ok(new OrderRecord(order.Id, order.OrderNumber, order.CustomerId, order.Status,
            order.TotalAmount, order.CreatedAt, currentItems, currentHistory));
    }
    if (order.Status is not ("InventoryReserved" or "Pending"))
        return Results.Conflict(new { detail = "This order cannot be cancelled." });

    var previousStatus = order.Status;
    var items = await db.OrderItems.Where(i => i.OrderId == order.Id).ToListAsync(ct);
    if (reliableWorkflowEnabled)
    {
        order.Status = "CancellationPending";
        var evt = new OrderCancellationRequestedV1(Guid.NewGuid(), order.Id, DateTimeOffset.UtcNow);
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = evt.EventId,
            EventType = nameof(OrderCancellationRequestedV1),
            PayloadJson = JsonSerializer.Serialize(evt)
        });
    }
    else
    {
        var inventoryClient = httpFactory.CreateClient("InventoryService");
        foreach (var item in items)
        {
            if (!item.InventoryReservationId.HasValue) return Results.Conflict(new { detail = "Reservation information is incomplete." });
            using var releaseRequest = new HttpRequestMessage(HttpMethod.Post, $"/internal/inventory/reservations/{item.InventoryReservationId}/release");
            releaseRequest.Headers.Add("X-Internal-Api-Key", builder.Configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production");
            var releaseResponse = await inventoryClient.SendAsync(releaseRequest, ct);
            if (!releaseResponse.IsSuccessStatusCode) return Results.StatusCode(503);
        }
        order.Status = "Cancelled";
    }
    order.UpdatedAt = DateTime.UtcNow;
    db.OrderStatusHistory.Add(new OrderStatusHistoryEntity
    {
        Id = Guid.NewGuid(),
        OrderId = order.Id,
        PreviousStatus = previousStatus,
        NewStatus = order.Status,
        Reason = "Customer cancellation requested"
    });
    await db.SaveChangesAsync(ct);
    var resultItems = items.Select(i => new OrderItem(i.ProductId, i.ProductName, i.UnitPrice, i.Quantity, i.TotalPrice, i.InventoryReservationId)).ToList();
    var history = await db.OrderStatusHistory.Where(h => h.OrderId == order.Id).OrderBy(h => h.ChangedAt)
        .Select(h => new OrderHistory(h.PreviousStatus, h.NewStatus, h.Reason, h.ChangedAt)).ToListAsync(ct);
    return Results.Ok(new OrderRecord(order.Id, order.OrderNumber, order.CustomerId, order.Status,
        order.TotalAmount, order.CreatedAt, resultItems, history));
}).RequireAuthorization();
app.MapGet("/api/orders/{id:guid}/history", async (HttpContext context, Guid id, OrderDbContext db, CancellationToken ct) =>
{
    var sub = Subject(context.User);
    var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
    if (order is null) return Results.NotFound();
    if (!context.User.IsInRole("Admin") && order.CustomerId != sub) return Results.Forbid();
    var history = await db.OrderStatusHistory.Where(h => h.OrderId == order.Id).OrderBy(h => h.ChangedAt)
        .Select(h => new OrderHistory(h.PreviousStatus, h.NewStatus, h.Reason, h.ChangedAt)).ToListAsync(ct);
    return Results.Ok(history);
}).RequireAuthorization();
app.MapGet("/internal/orders/{id:guid}", (HttpRequest request, Guid id, OrderDbContext db) =>
{
    var configured = builder.Configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production";
    if (!request.Headers.TryGetValue("X-Internal-Api-Key", out var supplied) ||
        supplied.ToString() != configured)
        return Results.Unauthorized();
    var order = db.Orders.FirstOrDefault(o => o.Id == id);
    return order is null
        ? Results.NotFound()
        : Results.Ok(new InternalOrderSnapshot(order.Id, order.CustomerId, order.Status,
            order.TotalAmount, "INR"));
}).AllowAnonymous();
app.MapPost("/internal/orders/{id:guid}/payment-succeeded", async (
    HttpRequest request,
    Guid id,
    OrderDbContext db,
    CancellationToken ct) =>
{
    var configured = builder.Configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production";
    if (!request.Headers.TryGetValue("X-Internal-Api-Key", out var supplied) ||
        supplied.ToString() != configured)
        return Results.Unauthorized();
    var order = await db.Orders.FirstOrDefaultAsync(x => x.Id == id, ct);
    if (order is null) return Results.NotFound();
    if (order.Status == "Confirmed") return Results.Ok(new { orderId = id, status = "Confirmed", duplicate = true });
    if (order.Status is not ("InventoryReserved" or "PaymentPending"))
        return Results.Conflict(new { detail = "Order is not eligible for payment confirmation." });
    var previous = order.Status;
    order.Status = "Confirmed";
    order.UpdatedAt = DateTime.UtcNow;
    db.OrderStatusHistory.Add(new OrderStatusHistoryEntity
    {
        Id = Guid.NewGuid(),
        OrderId = id,
        PreviousStatus = previous,
        NewStatus = "Confirmed",
        Reason = "Verified payment succeeded"
    });
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { orderId = id, status = "Confirmed", duplicate = false });
}).AllowAnonymous();
app.MapPost("/internal/orders/{id:guid}/payment-failed", async (
    HttpRequest request,
    Guid id,
    OrderDbContext db,
    CancellationToken ct) =>
{
    var configured = builder.Configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production";
    if (!request.Headers.TryGetValue("X-Internal-Api-Key", out var supplied) ||
        supplied.ToString() != configured)
        return Results.Unauthorized();
    var order = await db.Orders.FirstOrDefaultAsync(x => x.Id == id, ct);
    if (order is null) return Results.NotFound();
    if (order.Status == "CancellationPending") return Results.Ok(new { orderId = id, status = "CancellationPending", duplicate = true });
    if (order.Status is not ("InventoryReserved" or "PaymentPending"))
        return Results.Conflict(new { detail = "Order is not eligible for payment failure handling." });
    var previous = order.Status;
    order.Status = "CancellationPending";
    order.UpdatedAt = DateTime.UtcNow;
    db.OrderStatusHistory.Add(new OrderStatusHistoryEntity
    {
        Id = Guid.NewGuid(),
        OrderId = id,
        PreviousStatus = previous,
        NewStatus = "CancellationPending",
        Reason = "Verified payment failed"
    });
    var cancellationEvent = new OrderCancellationRequestedV1(
        Guid.NewGuid(),
        id,
        DateTimeOffset.UtcNow);
    db.OutboxMessages.Add(new OutboxMessage
    {
        Id = cancellationEvent.EventId,
        EventType = nameof(OrderCancellationRequestedV1),
        PayloadJson = JsonSerializer.Serialize(cancellationEvent)
    });
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { orderId = id, status = "CancellationPending", duplicate = false });
}).AllowAnonymous();
app.MapGet("/api/orders/admin", async (OrderDbContext db, CancellationToken ct) =>
{
    var entities = await db.Orders.ToListAsync(ct);
    var result = new List<OrderRecord>();
    foreach (var order in entities)
    {
        var items = await db.OrderItems.Where(i => i.OrderId == order.Id).Select(i => new OrderItem(
            i.ProductId, i.ProductName, i.UnitPrice, i.Quantity, i.TotalPrice, i.InventoryReservationId)).ToListAsync(ct);
        var history = await db.OrderStatusHistory.Where(h => h.OrderId == order.Id).OrderBy(h => h.ChangedAt)
            .Select(h => new OrderHistory(h.PreviousStatus, h.NewStatus, h.Reason, h.ChangedAt)).ToListAsync(ct);
        result.Add(new OrderRecord(order.Id, order.OrderNumber, order.CustomerId, order.Status,
            order.TotalAmount, order.CreatedAt, items, history));
    }
    return Results.Ok(result);
}).RequireAuthorization("Admin");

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
public record InternalOrderSnapshot(Guid Id, string CustomerId, string Status, decimal TotalAmount, string Currency);

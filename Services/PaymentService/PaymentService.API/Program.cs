using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using PaymentService.Application;
using PaymentService.Domain;
using PaymentService.Infrastructure.Data;
using PaymentService.Infrastructure.Providers;
using EnterpriseCommerce.Contracts;
using EnterpriseCommerce.Messaging;
using RabbitMQ.Client;
using PaymentService.API;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();

var paymentDb = builder.Configuration.GetConnectionString("PaymentDb");
if (!string.IsNullOrWhiteSpace(paymentDb))
    builder.Services.AddDbContext<PaymentDbContext>(options => options.UseSqlServer(paymentDb));

var authority = builder.Configuration["Authentication:Authority"] ?? "https://localhost:7101/";
var audience = builder.Configuration["Authentication:Audience"] ?? "enterprisecommerce-api";
var signingKey = builder.Configuration["Authentication:SigningKey"] ?? "development-only-signing-key-change-in-production";
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = false;
    options.Authority = authority;
    options.Audience = audience;
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = authority.TrimEnd('/'),
        ValidateAudience = true,
        ValidAudience = audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
        ValidateLifetime = true,
        NameClaimType = "sub",
        RoleClaimType = "role"
    };
});
builder.Services.AddAuthorization();
var paymentProvider = builder.Configuration["Payments:Provider"] ?? "Mock";
if (paymentProvider.Equals("Razorpay", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHttpClient(nameof(RazorpayPaymentProvider));
    builder.Services.AddSingleton<IPaymentProvider, RazorpayPaymentProvider>();
}
else
{
    builder.Services.AddSingleton<IPaymentProvider, MockPaymentProvider>();
}
if (builder.Configuration.GetValue<bool>("RabbitMq:Enabled"))
{
    var rabbitMq = builder.Configuration.GetSection("RabbitMq");
    var connection = await new ConnectionFactory
    {
        HostName = rabbitMq["HostName"] ?? "localhost",
        Port = int.TryParse(rabbitMq["Port"], out var port) ? port : 5672,
        VirtualHost = rabbitMq["VirtualHost"] ?? "/",
        UserName = rabbitMq["UserName"] ?? "ecdev",
        Password = rabbitMq["Password"] ?? ""
    }.CreateConnectionAsync();
    builder.Services.AddSingleton(connection);
    builder.Services.AddHostedService<PaymentOutboxDispatcher>();
}
builder.Services.AddHttpClient("OrderService", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Services:OrderService"] ?? "https://localhost:7401");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
});

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
    await db.Database.MigrateAsync();
}

static string Subject(ClaimsPrincipal principal) =>
    principal.FindFirstValue("sub") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

app.MapPost("/api/payments/checkout", async (
    HttpContext http,
    CheckoutRequestDto request,
    PaymentDbContext db,
    IPaymentProvider provider,
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    CancellationToken ct) =>
{
    var customerIdText = Subject(http.User);
    if (string.IsNullOrWhiteSpace(customerIdText))
        return Results.Unauthorized();

    var orderClient = httpClientFactory.CreateClient("OrderService");
    using var orderRequest = new HttpRequestMessage(
        HttpMethod.Get,
        $"/internal/orders/{request.OrderId}");
    orderRequest.Headers.Add(
        "X-Internal-Api-Key",
        configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production");
    var orderResponse = await orderClient.SendAsync(orderRequest, ct);
    if (orderResponse.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        return Results.StatusCode(503);
    if (orderResponse.StatusCode == System.Net.HttpStatusCode.NotFound)
        return Results.NotFound();
    if (!orderResponse.IsSuccessStatusCode)
        return Results.StatusCode(503);

    var snapshot = await orderResponse.Content.ReadFromJsonAsync<InternalOrderSnapshot>(cancellationToken: ct);
    if (snapshot is null)
        return Results.StatusCode(503);
    if (snapshot.CustomerId != customerIdText)
        return Results.Forbid();
    if (snapshot.Status != "InventoryReserved")
        return Results.Conflict(new { detail = "Payment is only allowed for InventoryReserved orders." });
    if (snapshot.TotalAmount <= 0)
        return Results.UnprocessableEntity(new { detail = "Order amount is invalid." });

    var idempotencyKey = request.IdempotencyKey?.Trim();
    if (string.IsNullOrWhiteSpace(idempotencyKey))
        idempotencyKey = $"checkout-{request.OrderId}";

    var existing = await db.Payments.FirstOrDefaultAsync(
        x => x.OrderId == request.OrderId && x.IdempotencyKey == idempotencyKey,
        ct);
    if (existing is not null)
    {
        return Results.Ok(new CheckoutResponse(
            existing.Id,
            existing.ProviderCheckoutId ?? "",
            existing.ProviderCheckoutId is null
                ? $"/payments/mock/{existing.Id}"
                : builder.Configuration["Payments:Provider"] == "Razorpay"
                    ? $"/payments/razorpay/{existing.Id}"
                    : $"/payments/mock/{existing.Id}",
            existing.Status.ToString()));
    }

    await using var transaction = await db.Database.BeginTransactionAsync(ct);
    var payment = new Payment
    {
        Id = Guid.NewGuid(),
        OrderId = snapshot.Id,
        CustomerId = snapshot.CustomerId,
        Amount = snapshot.TotalAmount,
        Currency = snapshot.Currency,
        Status = PaymentStatus.ProviderPending,
        IdempotencyKey = idempotencyKey
    };

    var amountMinor = checked((long)(payment.Amount * 100m));
    var checkout = await provider.CreateCheckoutAsync(
        new CheckoutRequest(payment.Id, amountMinor, payment.Currency),
        idempotencyKey,
        ct);

    payment.ProviderCheckoutId = checkout.ProviderCheckoutId;
    db.Payments.Add(payment);
    db.PaymentAttempts.Add(new PaymentAttempt
    {
        PaymentId = payment.Id,
        ProviderRequestId = checkout.ProviderCheckoutId,
        Status = "ProviderPending",
        ResponseJson = null
    });
    await db.SaveChangesAsync(ct);
    await transaction.CommitAsync(ct);

    return Results.Ok(new CheckoutResponse(
        payment.Id,
        checkout.ProviderCheckoutId,
        checkout.CheckoutUrl,
        payment.Status.ToString()));
}).RequireAuthorization();

app.MapGet("/api/payments/config", (IConfiguration configuration) =>
{
    var provider = configuration["Payments:Provider"] ?? "Mock";
    return Results.Ok(new PaymentConfig(
        provider,
        provider == "Razorpay"
            ? configuration["Razorpay:KeyId"] ?? ""
            : ""));
}).AllowAnonymous();

app.MapGet("/api/payments/{id:guid}", async (
    HttpContext http,
    Guid id,
    PaymentDbContext db,
    CancellationToken ct) =>
{
    var subject = Subject(http.User);
    if (string.IsNullOrWhiteSpace(subject))
        return Results.Unauthorized();
    var payment = await db.Payments.FirstOrDefaultAsync(x => x.Id == id, ct);
    if (payment is null)
        return Results.NotFound();
    if (!http.User.IsInRole("Admin") && payment.CustomerId != subject)
        return Results.Forbid();
    return Results.Ok(new PaymentView(
        payment.Id,
        payment.OrderId,
        payment.Status.ToString(),
        payment.Amount,
        payment.Currency,
        payment.ProviderCheckoutId));
}).RequireAuthorization();

app.MapPost("/api/payments/webhooks/razorpay", async (
    HttpRequest request,
    PaymentDbContext db,
    IPaymentProvider provider,
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    CancellationToken ct) =>
{
    using var ms = new MemoryStream();
    await request.Body.CopyToAsync(ms, ct);
    var raw = ms.ToArray();
    var signature = request.Headers["X-Razorpay-Signature"].ToString();
    if (!await provider.VerifyWebhookAsync(raw, signature, ct))
        return Results.Unauthorized();

    using var document = System.Text.Json.JsonDocument.Parse(raw);
    var root = document.RootElement;
    var eventName = root.TryGetProperty("event", out var eventElement)
        ? eventElement.GetString() ?? ""
        : "";
    var entity = root
        .GetProperty("payload")
        .GetProperty("payment")
        .GetProperty("entity");
    var providerPaymentId = entity.GetProperty("id").GetString() ?? "";
    var providerOrderId = entity.TryGetProperty("order_id", out var orderElement)
        ? orderElement.GetString() ?? ""
        : "";
    var eventId = providerPaymentId + ":" + eventName;

    await using var transaction = await db.Database.BeginTransactionAsync(ct);
    if (await db.PaymentWebhooks.AnyAsync(
        x => x.ProviderEventId == eventId,
        ct))
        return Results.Ok(new { duplicate = true });

    db.PaymentWebhooks.Add(new PaymentWebhook
    {
        ProviderEventId = eventId,
        SignatureVerified = true,
        ProcessedAtUtc = DateTimeOffset.UtcNow
    });
    var payment = await db.Payments.FirstOrDefaultAsync(
        x => x.ProviderCheckoutId == providerOrderId,
        ct);
    if (payment is not null)
    {
        var success = eventName == "payment.captured";
        payment.Status = success ? PaymentStatus.Succeeded : PaymentStatus.Failed;
        payment.ProviderPaymentId = providerPaymentId;
        payment.UpdatedAtUtc = DateTimeOffset.UtcNow;

        var eventIdForOutbox = Guid.NewGuid();
        db.OutboxMessages.Add(success
            ? new OutboxMessage
            {
                Id = eventIdForOutbox,
                EventType = nameof(PaymentSucceededV1),
                PayloadJson = System.Text.Json.JsonSerializer.Serialize(
                    new PaymentSucceededV1(
                        eventIdForOutbox,
                        payment.Id,
                        payment.OrderId,
                        providerPaymentId,
                        DateTimeOffset.UtcNow))
            }
            : new OutboxMessage
            {
                Id = eventIdForOutbox,
                EventType = nameof(PaymentFailedV1),
                PayloadJson = System.Text.Json.JsonSerializer.Serialize(
                    new PaymentFailedV1(
                        eventIdForOutbox,
                        payment.Id,
                        payment.OrderId,
                        eventName,
                        DateTimeOffset.UtcNow))
            });
        await db.SaveChangesAsync(ct);

        var orderClient = httpClientFactory.CreateClient("OrderService");
        using var stateRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/internal/orders/{payment.OrderId}/{(success ? "payment-succeeded" : "payment-failed")}");
        stateRequest.Headers.Add(
            "X-Internal-Api-Key",
            configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production");
        var stateResponse = await orderClient.SendAsync(stateRequest, ct);
        if (!stateResponse.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Order state update failed with status {(int)stateResponse.StatusCode}");
    }
    await transaction.CommitAsync(ct);
    return Results.Ok(new { duplicate = false });
}).AllowAnonymous();

app.MapPost("/api/payments/webhooks/mock", async (
    HttpRequest request,
    PaymentDbContext db,
    IPaymentProvider provider,
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    CancellationToken ct) =>
{
    using var ms = new MemoryStream();
    await request.Body.CopyToAsync(ms, ct);
    var raw = ms.ToArray();
    var signature = request.Headers["X-Mock-Signature"].ToString();
    if (!await provider.VerifyWebhookAsync(raw, signature, ct))
        return Results.Unauthorized();

    var body = System.Text.Json.JsonSerializer.Deserialize<MockWebhookRequest>(
        raw,
        new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
    if (body is null)
        return Results.BadRequest();

    await using var transaction = await db.Database.BeginTransactionAsync(ct);
    var duplicate = await db.PaymentWebhooks.FirstOrDefaultAsync(
        x => x.ProviderEventId == body.EventId,
        ct);
    if (duplicate is not null)
        return Results.Ok(new { duplicate = true });

    db.PaymentWebhooks.Add(new PaymentWebhook
    {
        ProviderEventId = body.EventId,
        SignatureVerified = true,
        ProcessedAtUtc = DateTimeOffset.UtcNow
    });
    var payment = await db.Payments.FirstOrDefaultAsync(x => x.Id == body.PaymentId, ct);
    if (payment is not null)
    {
        payment.Status = body.Success ? PaymentStatus.Succeeded : PaymentStatus.Failed;
        payment.ProviderPaymentId = body.ProviderPaymentId;
        payment.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var paymentEventId = Guid.NewGuid();
        db.OutboxMessages.Add(body.Success
            ? new OutboxMessage
            {
                Id = paymentEventId,
                EventType = nameof(PaymentSucceededV1),
                PayloadJson = System.Text.Json.JsonSerializer.Serialize(
                    new PaymentSucceededV1(
                        paymentEventId,
                        payment.Id,
                        payment.OrderId,
                        payment.ProviderPaymentId ?? "",
                        DateTimeOffset.UtcNow))
            }
            : new OutboxMessage
            {
                Id = paymentEventId,
                EventType = nameof(PaymentFailedV1),
                PayloadJson = System.Text.Json.JsonSerializer.Serialize(
                    new PaymentFailedV1(
                        paymentEventId,
                        payment.Id,
                        payment.OrderId,
                        "ProviderPaymentFailed",
                        DateTimeOffset.UtcNow))
            });
    }
    await db.SaveChangesAsync(ct);
    if (payment is not null)
    {
        var orderClient = httpClientFactory.CreateClient("OrderService");
        using var stateRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/internal/orders/{payment.OrderId}/{(body.Success ? "payment-succeeded" : "payment-failed")}");
        stateRequest.Headers.Add(
            "X-Internal-Api-Key",
            configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production");
        var stateResponse = await orderClient.SendAsync(stateRequest, ct);
        if (!stateResponse.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Order state update failed with status {(int)stateResponse.StatusCode}");
    }
    await transaction.CommitAsync(ct);
    return Results.Ok(new { duplicate = false });
}).AllowAnonymous();

app.MapPost("/api/payments/{id:guid}/refund", async (
    HttpContext http,
    Guid id,
    PaymentDbContext db,
    IPaymentProvider provider,
    CancellationToken ct) =>
{
    var subject = Subject(http.User);
    if (!http.User.IsInRole("Admin"))
        return Results.Forbid();
    var payment = await db.Payments.FirstOrDefaultAsync(x => x.Id == id, ct);
    if (payment is null)
        return Results.NotFound();
    if (payment.Status == PaymentStatus.Refunded)
        return Results.Ok(new { paymentId = payment.Id, status = "Refunded", duplicate = true });

    var refundIdempotencyKey = $"refund-{payment.Id}";
    var existingRefund = await db.Refunds.FirstOrDefaultAsync(
        x => x.PaymentId == payment.Id && x.Status == "Succeeded",
        ct);
    if (existingRefund is not null)
        return Results.Ok(new { paymentId = payment.Id, status = "Refunded", duplicate = true });

    await provider.RefundAsync(
        payment.ProviderPaymentId ?? $"mock_{payment.Id:N}",
        checked((long)(payment.Amount * 100m)),
        refundIdempotencyKey,
        ct);
    payment.Status = PaymentStatus.RefundPending;
    db.Refunds.Add(new Refund
    {
        PaymentId = payment.Id,
        Amount = payment.Amount,
        ProviderRefundId = $"mock_refund_{payment.Id:N}",
        Status = "Succeeded"
    });
    payment.Status = PaymentStatus.Refunded;
    payment.UpdatedAtUtc = DateTimeOffset.UtcNow;
    var refundEventId = Guid.NewGuid();
    db.OutboxMessages.Add(new OutboxMessage
    {
        Id = refundEventId,
        EventType = nameof(PaymentRefundedV1),
        PayloadJson = System.Text.Json.JsonSerializer.Serialize(
            new PaymentRefundedV1(
                refundEventId,
                payment.Id,
                payment.OrderId,
                payment.Amount,
                DateTimeOffset.UtcNow))
    });
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { paymentId = payment.Id, status = "Refunded", duplicate = false });
}).RequireAuthorization();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.Run();

public record CheckoutRequestDto(Guid OrderId, string? IdempotencyKey);
public record CheckoutResponse(Guid PaymentId, string ProviderCheckoutId, string CheckoutUrl, string Status);
public record PaymentView(Guid Id, Guid OrderId, string Status, decimal Amount, string Currency, string? ProviderCheckoutId);
public record InternalOrderSnapshot(Guid Id, string CustomerId, string Status, decimal TotalAmount, string Currency);
public record MockWebhookRequest(string EventId, Guid PaymentId, bool Success, string? ProviderPaymentId);
public record PaymentConfig(string Provider, string KeyId);

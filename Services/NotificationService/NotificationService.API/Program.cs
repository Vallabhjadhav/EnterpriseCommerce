using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using NotificationService.Application;
using NotificationService.Domain;
using NotificationService.Infrastructure.Data;
using NotificationService.Infrastructure.Providers;
using NotificationService.API;
using RabbitMQ.Client;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();

var notificationDb = builder.Configuration.GetConnectionString("NotificationDb");
if (!string.IsNullOrWhiteSpace(notificationDb))
    builder.Services.AddDbContext<NotificationDbContext>(options => options.UseSqlServer(notificationDb));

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
var notificationProvider =
    builder.Configuration["Notifications:Provider"] ?? "Mock";
if (notificationProvider.Equals(
    "AzureCommunicationServices",
    StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<INotificationSender, AzureCommunicationEmailSender>();
}
else
{
    builder.Services.AddSingleton<INotificationSender, MockNotificationSender>();
}
builder.Services.AddHostedService<NotificationDeliveryWorker>();
var notificationRabbitEnabled =
    builder.Configuration.GetValue<bool>("RabbitMq:Enabled");
if (notificationRabbitEnabled)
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
    builder.Services.AddHostedService<NotificationEventConsumer>();
}

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
    await db.Database.MigrateAsync();
}

static string Subject(ClaimsPrincipal principal) =>
    principal.FindFirstValue("sub") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

app.MapPost("/api/notifications/test", async (
    HttpContext http,
    NotificationDbContext db,
    CancellationToken ct) =>
{
    var subject = Subject(http.User);
    if (string.IsNullOrWhiteSpace(subject))
        return Results.Unauthorized();
    var eventId = Guid.NewGuid();
    var existing = await db.NotificationMessages.FirstOrDefaultAsync(
        x => x.EventId == eventId,
        ct);
    if (existing is not null)
        return Results.Ok(existing);
    var notification = new NotificationMessage
    {
        EventId = eventId,
        RecipientUserId = subject,
        Channel = "Email",
        Subject = "EnterpriseCommerce test notification",
        Body = "<p>This is a test notification.</p>"
    };
    db.NotificationMessages.Add(notification);
    await db.SaveChangesAsync(ct);
    return Results.Ok(notification);
}).RequireAuthorization();

app.MapGet("/api/notifications", async (
    HttpContext http,
    NotificationDbContext db,
    CancellationToken ct) =>
{
    var subject = Subject(http.User);
    if (string.IsNullOrWhiteSpace(subject))
        return Results.Unauthorized();
    var notifications = await db.NotificationMessages
        .Where(x => x.RecipientUserId == subject)
        .OrderByDescending(x => x.CreatedAtUtc)
        .ToListAsync(ct);
    return Results.Ok(notifications);
}).RequireAuthorization();

app.MapPost("/api/notifications/{id:guid}/read", async (
    HttpContext http,
    Guid id,
    NotificationDbContext db,
    CancellationToken ct) =>
{
    var subject = Subject(http.User);
    if (string.IsNullOrWhiteSpace(subject))
        return Results.Unauthorized();
    var notification = await db.NotificationMessages.FirstOrDefaultAsync(
        x => x.Id == id && x.RecipientUserId == subject,
        ct);
    if (notification is null)
        return Results.NotFound();
    notification.IsRead = true;
    await db.SaveChangesAsync(ct);
    return Results.Ok(notification);
}).RequireAuthorization();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.Run();

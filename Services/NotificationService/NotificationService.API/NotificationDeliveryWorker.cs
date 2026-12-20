using Microsoft.EntityFrameworkCore;
using NotificationService.Application;
using NotificationService.Domain;
using NotificationService.Infrastructure.Data;

namespace NotificationService.API;

public sealed class NotificationDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    INotificationSender sender,
    ILogger<NotificationDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await SendPendingAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task SendPendingAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        var now = DateTimeOffset.UtcNow;
        var pending = await db.NotificationMessages
            .Where(x => x.Status == NotificationStatus.Pending &&
                        (x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now))
            .Take(20)
            .ToListAsync(ct);
        foreach (var notification in pending)
        {
            try
            {
                var providerMessageId = await sender.SendAsync(
                    new EmailMessage(
                        $"{notification.RecipientUserId}@enterprisecommerce.local",
                        notification.Subject,
                        notification.Body),
                    ct);
                notification.Status = NotificationStatus.Sent;
                notification.SentAtUtc = DateTimeOffset.UtcNow;
                notification.ProviderMessageId = providerMessageId;
            }
            catch (Exception exception)
            {
                notification.Attempts++;
                notification.NextAttemptAtUtc = DateTimeOffset.UtcNow.AddSeconds(
                    Math.Min(300, 2 * Math.Pow(2, Math.Min(notification.Attempts, 8))));
                notification.Status = NotificationStatus.Pending;
                logger.LogWarning(exception,
                    "Notification {NotificationId} delivery failed",
                    notification.Id);
            }
        }
        await db.SaveChangesAsync(ct);
    }
}

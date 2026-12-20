using EnterpriseCommerce.Messaging;
using Microsoft.EntityFrameworkCore;
using OrderService.Infrastructure.Data;

namespace OrderService.API.Workers;

public sealed class OrderOutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    RabbitMqPublisher publisher,
    ILogger<OrderOutboxDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchBatchAsync(stoppingToken);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Order outbox dispatch failed");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task DispatchBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        var now = DateTimeOffset.UtcNow;

        var batch = await db.OutboxMessages
            .Where(x => x.PublishedAtUtc == null &&
                        (x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now))
            .OrderBy(x => x.CreatedAtUtc)
            .Take(20)
            .ToListAsync(cancellationToken);

        foreach (var message in batch)
        {
            var routingKey = message.EventType switch
            {
                "OrderPlacedV1" => "order.placed.v1",
                "OrderCancellationRequestedV1" => "order.cancel.requested.v1",
                _ => $"order.{message.EventType.ToLowerInvariant()}.v1"
            };

            try
            {
                await publisher.PublishAsync(routingKey, message.PayloadJson, cancellationToken);
                message.PublishedAtUtc = DateTimeOffset.UtcNow;
                message.LastError = null;
            }
            catch (Exception exception)
            {
                message.Attempts++;
                message.NextAttemptAtUtc = DateTimeOffset.UtcNow.AddSeconds(
                    Math.Min(300, 2 * Math.Pow(2, Math.Min(message.Attempts, 8))));
                message.LastError = exception.Message;
                logger.LogWarning(exception, "Order outbox message {MessageId} could not publish", message.Id);
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

using EnterpriseCommerce.Messaging;
using Microsoft.EntityFrameworkCore;
using PaymentService.Infrastructure.Data;
using RabbitMQ.Client;
using EnterpriseCommerce.Contracts;

namespace PaymentService.API;

public sealed class PaymentOutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IConnection connection,
    ILogger<PaymentOutboxDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var channel =
            await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await channel.ExchangeDeclareAsync(
            "enterprisecommerce.events",
            ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            await DispatchBatchAsync(channel, stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task DispatchBatchAsync(
        IChannel channel,
        CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        var now = DateTimeOffset.UtcNow;
        var batch = await db.OutboxMessages
            .Where(x => x.PublishedAtUtc == null &&
                        (x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now))
            .Take(20)
            .ToListAsync(ct);

        foreach (var message in batch)
        {
            var routingKey = message.EventType switch
            {
                nameof(PaymentSucceededV1) => "payment.succeeded.v1",
                nameof(PaymentFailedV1) => "payment.failed.v1",
                nameof(PaymentRefundedV1) => "payment.refunded.v1",
                _ => $"payment.{message.EventType.ToLowerInvariant()}.v1"
            };
            try
            {
                var properties = new BasicProperties
                {
                    Persistent = true,
                    ContentType = "application/json"
                };
                await channel.BasicPublishAsync(
                    "enterprisecommerce.events",
                    routingKey,
                    mandatory: true,
                    basicProperties: properties,
                    body: System.Text.Encoding.UTF8.GetBytes(message.PayloadJson),
                    cancellationToken: ct);
                message.PublishedAtUtc = DateTimeOffset.UtcNow;
                message.LastError = null;
            }
            catch (Exception exception)
            {
                message.Attempts++;
                message.NextAttemptAtUtc = DateTimeOffset.UtcNow.AddSeconds(
                    Math.Min(300, 2 * Math.Pow(2, Math.Min(message.Attempts, 8))));
                message.LastError = exception.Message;
                logger.LogWarning(
                    exception,
                    "Payment outbox message {MessageId} could not publish",
                    message.Id);
            }
        }
        await db.SaveChangesAsync(ct);
    }
}

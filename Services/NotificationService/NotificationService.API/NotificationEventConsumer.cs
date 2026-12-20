using System.Text;
using System.Text.Json;
using EnterpriseCommerce.Contracts;
using Microsoft.EntityFrameworkCore;
using NotificationService.Domain;
using NotificationService.Infrastructure.Data;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationService.API;

public sealed class NotificationEventConsumer(
    IConnection connection,
    IServiceScopeFactory scopeFactory,
    ILogger<NotificationEventConsumer> logger) : BackgroundService
{
    private IChannel? _channel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await _channel.ExchangeDeclareAsync(
            "enterprisecommerce.events",
            ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: stoppingToken);
        await _channel.QueueDeclareAsync(
            "notifications.events",
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);
        foreach (var routingKey in new[]
                 {
                     "payment.succeeded.v1",
                     "payment.failed.v1",
                     "payment.refunded.v1"
                 })
        {
            await _channel.QueueBindAsync(
                "notifications.events",
                "enterprisecommerce.events",
                routingKey,
                arguments: null,
                cancellationToken: stoppingToken);
        }

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            try
            {
                await ProcessAsync(delivery, stoppingToken);
                await _channel.BasicAckAsync(
                    delivery.DeliveryTag,
                    multiple: false,
                    cancellationToken: stoppingToken);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Notification event processing failed");
                await _channel.BasicNackAsync(
                    delivery.DeliveryTag,
                    multiple: false,
                    requeue: true,
                    cancellationToken: stoppingToken);
            }
        };
        await _channel.BasicConsumeAsync(
            "notifications.events",
            autoAck: false,
            consumer,
            cancellationToken: stoppingToken);
        await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
    }

    private async Task ProcessAsync(
        BasicDeliverEventArgs delivery,
        CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        Guid eventId;
        string recipientId;
        string subject;
        string body;

        if (delivery.RoutingKey == "payment.succeeded.v1")
        {
            var evt = JsonSerializer.Deserialize<PaymentSucceededV1>(
                Encoding.UTF8.GetString(delivery.Body.Span),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidDataException("Invalid payment success event");
            eventId = evt.EventId;
            recipientId = evt.OrderId.ToString();
            subject = "Payment confirmed";
            body = $"<p>Payment for order {evt.OrderId} was confirmed.</p>";
        }
        else if (delivery.RoutingKey == "payment.failed.v1")
        {
            var evt = JsonSerializer.Deserialize<PaymentFailedV1>(
                Encoding.UTF8.GetString(delivery.Body.Span),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidDataException("Invalid payment failure event");
            eventId = evt.EventId;
            recipientId = evt.OrderId.ToString();
            subject = "Payment failed";
            body = $"<p>Payment for order {evt.OrderId} failed.</p>";
        }
        else
        {
            var evt = JsonSerializer.Deserialize<PaymentRefundedV1>(
                Encoding.UTF8.GetString(delivery.Body.Span),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidDataException("Invalid payment refund event");
            eventId = evt.EventId;
            recipientId = evt.OrderId.ToString();
            subject = "Payment refunded";
            body = $"<p>Payment for order {evt.OrderId} was refunded.</p>";
        }

        var duplicate = await db.NotificationMessages.AnyAsync(
            x => x.EventId == eventId &&
                 x.RecipientUserId == recipientId &&
                 x.Channel == "Email",
            ct);
        if (!duplicate)
        {
            db.NotificationMessages.Add(new NotificationMessage
            {
                EventId = eventId,
                RecipientUserId = recipientId,
                Channel = "Email",
                Subject = subject,
                Body = body
            });
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_channel is not null)
            await _channel.DisposeAsync();
        await base.StopAsync(cancellationToken);
    }
}

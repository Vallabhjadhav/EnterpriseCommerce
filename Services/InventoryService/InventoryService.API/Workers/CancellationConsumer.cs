using System.Text;
using System.Text.Json;
using EnterpriseCommerce.Contracts;
using EnterpriseCommerce.Messaging;
using InventoryService.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace InventoryService.API.Workers;

public sealed class CancellationConsumer(
    IConnection connection,
    IServiceScopeFactory scopeFactory,
    ILogger<CancellationConsumer> logger) : BackgroundService
{
    private IChannel? _channel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await _channel.ExchangeDeclareAsync("enterprisecommerce.events", ExchangeType.Topic,
            durable: true, autoDelete: false, cancellationToken: stoppingToken);
        await _channel.QueueDeclareAsync("inventory.cancellations", durable: true, exclusive: false,
            autoDelete: false, arguments: null, cancellationToken: stoppingToken);
        await _channel.QueueBindAsync("inventory.cancellations", "enterprisecommerce.events",
            "order.cancel.requested.v1", arguments: null, cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            try
            {
                await ProcessAsync(delivery, stoppingToken);
                await _channel.BasicAckAsync(delivery.DeliveryTag, false, stoppingToken);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Cancellation processing failed");
                await _channel.BasicNackAsync(delivery.DeliveryTag, false, true, stoppingToken);
            }
        };
        await _channel.BasicConsumeAsync("inventory.cancellations", false, consumer, cancellationToken: stoppingToken);
        await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
    }

    private async Task ProcessAsync(BasicDeliverEventArgs delivery, CancellationToken ct)
    {
        var evt = JsonSerializer.Deserialize<OrderCancellationRequestedV1>(
            Encoding.UTF8.GetString(delivery.Body.Span),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("Invalid cancellation payload");

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        const string consumerName = "CancellationConsumer";
        if (await db.InboxMessages.AnyAsync(x => x.EventId == evt.EventId && x.ConsumerName == consumerName, ct))
        {
            await transaction.CommitAsync(ct);
            return;
        }
        db.InboxMessages.Add(new InboxMessage { EventId = evt.EventId, ConsumerName = consumerName });

        var reservations = await db.StockReservations.Where(x => x.OrderId == evt.OrderId).ToListAsync(ct);
        foreach (var reservation in reservations.Where(x => x.Status == "Reserved"))
        {
            var inventory = await db.InventoryItems.FirstOrDefaultAsync(x => x.ProductId == reservation.ProductId, ct);
            if (inventory is not null)
            {
                inventory.QuantityAvailable += reservation.Quantity;
                inventory.QuantityReserved = Math.Max(0, inventory.QuantityReserved - reservation.Quantity);
                inventory.UpdatedAt = DateTime.UtcNow;
            }
            reservation.Status = "Released";
        }

        var released = new InventoryReleasedV1(Guid.NewGuid(), evt.OrderId, DateTimeOffset.UtcNow);
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = released.EventId,
            EventType = nameof(InventoryReleasedV1),
            PayloadJson = JsonSerializer.Serialize(released)
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}

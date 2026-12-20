using System.Text;
using System.Text.Json;
using EnterpriseCommerce.Contracts;
using EnterpriseCommerce.Messaging;
using Microsoft.EntityFrameworkCore;
using OrderService.Infrastructure.Data;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace OrderService.API.Workers;

public sealed class InventoryOutcomeConsumer(
    IConnection connection,
    IServiceScopeFactory scopeFactory,
    ILogger<InventoryOutcomeConsumer> logger) : BackgroundService
{
    private IChannel? _channel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await _channel.ExchangeDeclareAsync("enterprisecommerce.events", ExchangeType.Topic,
            durable: true, autoDelete: false, cancellationToken: stoppingToken);
        await _channel.QueueDeclareAsync("orders.inventory", durable: true, exclusive: false,
            autoDelete: false, arguments: null, cancellationToken: stoppingToken);

        foreach (var routingKey in new[] { "inventory.reserved.v1", "inventory.reservation.rejected.v1", "inventory.released.v1" })
        {
            await _channel.QueueBindAsync("orders.inventory", "enterprisecommerce.events",
                routingKey, arguments: null, cancellationToken: stoppingToken);
        }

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
                logger.LogError(exception, "Inventory outcome processing failed");
                await _channel.BasicNackAsync(delivery.DeliveryTag, false, true, stoppingToken);
            }
        };
        await _channel.BasicConsumeAsync("orders.inventory", false, consumer, cancellationToken: stoppingToken);
        await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
    }

    private async Task ProcessAsync(BasicDeliverEventArgs delivery, CancellationToken ct)
    {
        var json = Encoding.UTF8.GetString(delivery.Body.Span);
        var routingKey = delivery.RoutingKey;
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        if (routingKey == "inventory.reserved.v1")
        {
            var evt = JsonSerializer.Deserialize<InventoryReservedV1>(json,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidDataException("Invalid InventoryReservedV1 payload");
            var consumerName = nameof(InventoryOutcomeConsumer);
            if (await db.InboxMessages.AnyAsync(x => x.EventId == evt.EventId && x.ConsumerName == consumerName, ct))
            {
                await transaction.CommitAsync(ct);
                return;
            }
            db.InboxMessages.Add(new InboxMessage { EventId = evt.EventId, ConsumerName = consumerName });
            var order = await db.Orders.FirstOrDefaultAsync(x => x.Id == evt.OrderId, ct);
            if (order is not null && order.Status == "Pending")
            {
                foreach (var item in await db.OrderItems.Where(x => x.OrderId == order.Id).ToListAsync(ct))
                {
                    if (evt.ReservationIdsByProduct.TryGetValue(item.ProductId, out var reservationId))
                        item.InventoryReservationId = reservationId;
                }
                var previous = order.Status;
                order.Status = "InventoryReserved";
                order.UpdatedAt = DateTime.UtcNow;
                db.OrderStatusHistory.Add(new OrderStatusHistoryEntity
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, PreviousStatus = previous,
                    NewStatus = order.Status, Reason = "Inventory reservation succeeded"
                });
            }
        }
        else if (routingKey == "inventory.reservation.rejected.v1")
        {
            var evt = JsonSerializer.Deserialize<InventoryReservationRejectedV1>(json,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidDataException("Invalid InventoryReservationRejectedV1 payload");
            var consumerName = nameof(InventoryOutcomeConsumer);
            if (await db.InboxMessages.AnyAsync(x => x.EventId == evt.EventId && x.ConsumerName == consumerName, ct))
            {
                await transaction.CommitAsync(ct);
                return;
            }
            db.InboxMessages.Add(new InboxMessage { EventId = evt.EventId, ConsumerName = consumerName });
            var order = await db.Orders.FirstOrDefaultAsync(x => x.Id == evt.OrderId, ct);
            if (order is not null && order.Status == "Pending")
            {
                var previous = order.Status;
                order.Status = "Failed";
                order.UpdatedAt = DateTime.UtcNow;
                db.OrderStatusHistory.Add(new OrderStatusHistoryEntity
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, PreviousStatus = previous,
                    NewStatus = order.Status, Reason = evt.Reason
                });
            }
        }
        else
        {
            var evt = JsonSerializer.Deserialize<InventoryReleasedV1>(json,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidDataException("Invalid InventoryReleasedV1 payload");
            var consumerName = nameof(InventoryOutcomeConsumer);
            if (await db.InboxMessages.AnyAsync(x => x.EventId == evt.EventId && x.ConsumerName == consumerName, ct))
            {
                await transaction.CommitAsync(ct);
                return;
            }
            db.InboxMessages.Add(new InboxMessage { EventId = evt.EventId, ConsumerName = consumerName });
            var order = await db.Orders.FirstOrDefaultAsync(x => x.Id == evt.OrderId, ct);
            if (order is not null && order.Status == "CancellationPending")
            {
                var previous = order.Status;
                order.Status = "Cancelled";
                order.UpdatedAt = DateTime.UtcNow;
                db.OrderStatusHistory.Add(new OrderStatusHistoryEntity
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, PreviousStatus = previous,
                    NewStatus = order.Status, Reason = "Inventory released"
                });
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_channel is not null) await _channel.DisposeAsync();
        await base.StopAsync(cancellationToken);
    }
}

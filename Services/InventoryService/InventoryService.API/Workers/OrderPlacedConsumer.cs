using System.Text;
using System.Text.Json;
using EnterpriseCommerce.Contracts;
using EnterpriseCommerce.Messaging;
using InventoryService.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace InventoryService.API.Workers;

public sealed class OrderPlacedConsumer(
    IConnection connection,
    IServiceScopeFactory scopeFactory,
    ILogger<OrderPlacedConsumer> logger) : BackgroundService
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
            "inventory.orders",
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);
        await _channel.QueueBindAsync(
            "inventory.orders",
            "enterprisecommerce.events",
            "order.placed.v1",
            arguments: null,
            cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            try
            {
                await ProcessAsync(delivery, stoppingToken);
                await _channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "OrderPlacedV1 processing failed for delivery {DeliveryTag}", delivery.DeliveryTag);
                await _channel.BasicNackAsync(
                    delivery.DeliveryTag,
                    multiple: false,
                    requeue: true,
                    cancellationToken: stoppingToken);
            }
        };

        await _channel.BasicConsumeAsync(
            "inventory.orders",
            autoAck: false,
            consumer,
            cancellationToken: stoppingToken);

        await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
    }

    private async Task ProcessAsync(BasicDeliverEventArgs delivery, CancellationToken cancellationToken)
    {
        var evt = JsonSerializer.Deserialize<OrderPlacedV1>(
            Encoding.UTF8.GetString(delivery.Body.Span),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (evt is null)
            throw new InvalidDataException("Invalid OrderPlacedV1 payload");

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var consumerName = nameof(OrderPlacedConsumer);
        var duplicate = await db.InboxMessages.AnyAsync(
            x => x.EventId == evt.EventId && x.ConsumerName == consumerName,
            cancellationToken);
        if (duplicate)
        {
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        db.InboxMessages.Add(new InboxMessage
        {
            EventId = evt.EventId,
            ConsumerName = consumerName,
            ProcessedAtUtc = DateTimeOffset.UtcNow
        });

        var reservationIds = new Dictionary<Guid, Guid>();
        var newlyReservedIds = new List<Guid>();
        string? rejectionReason = null;
        foreach (var line in evt.Lines)
        {
            var existing = await db.StockReservations.FirstOrDefaultAsync(
                x => x.OrderId == evt.OrderId && x.ProductId == line.ProductId,
                cancellationToken);
            if (existing is not null)
            {
                reservationIds[line.ProductId] = existing.Id;
                continue;
            }

            var inventory = await db.InventoryItems.FirstOrDefaultAsync(
                x => x.ProductId == line.ProductId,
                cancellationToken);
            if (inventory is null || inventory.QuantityAvailable < line.Quantity)
            {
                rejectionReason = $"Insufficient stock for product {line.ProductId}";
                break;
            }

            inventory.QuantityAvailable -= line.Quantity;
            inventory.QuantityReserved += line.Quantity;
            inventory.UpdatedAt = DateTime.UtcNow;

            var reservation = new StockReservationEntity
            {
                Id = Guid.NewGuid(),
                OrderId = evt.OrderId,
                ProductId = line.ProductId,
                Quantity = line.Quantity,
                Status = "Reserved",
                ExpiresAt = DateTime.UtcNow.AddMinutes(15)
            };
            db.StockReservations.Add(reservation);
            reservationIds[line.ProductId] = reservation.Id;
            newlyReservedIds.Add(reservation.Id);
        }

        if (rejectionReason is not null)
        {
            foreach (var reservationId in newlyReservedIds)
            {
                var reservation = await db.StockReservations.FirstOrDefaultAsync(
                    x => x.Id == reservationId,
                    cancellationToken);
                if (reservation is not null && reservation.Status == "Reserved")
                {
                    reservation.Status = "Released";
                    var inventory = await db.InventoryItems.FirstOrDefaultAsync(
                        x => x.ProductId == reservation.ProductId,
                        cancellationToken);
                    if (inventory is not null)
                    {
                        inventory.QuantityAvailable += reservation.Quantity;
                        inventory.QuantityReserved -= reservation.Quantity;
                        inventory.UpdatedAt = DateTime.UtcNow;
                    }
                }
            }

            var rejection = new InventoryReservationRejectedV1(
                Guid.NewGuid(),
                evt.OrderId,
                rejectionReason,
                DateTimeOffset.UtcNow);
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = rejection.EventId,
                EventType = nameof(InventoryReservationRejectedV1),
                PayloadJson = JsonSerializer.Serialize(rejection)
            });
        }
        else
        {
            var reserved = new InventoryReservedV1(
                Guid.NewGuid(),
                evt.OrderId,
                reservationIds,
                DateTimeOffset.UtcNow);
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = reserved.EventId,
                EventType = nameof(InventoryReservedV1),
                PayloadJson = JsonSerializer.Serialize(reserved)
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_channel is not null)
            await _channel.DisposeAsync();
        await base.StopAsync(cancellationToken);
    }
}

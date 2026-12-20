using Microsoft.EntityFrameworkCore;
using OrderService.Infrastructure.Data;

namespace OrderService.API.Workers;

public sealed class OrderReconciliationWorker(
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<OrderReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await ReconcileAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private async Task ReconcileAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        var threshold = DateTime.UtcNow.AddMinutes(-2);
        var stuck = await db.Orders
            .Where(x => (x.Status == "Pending" || x.Status == "CancellationPending") && x.UpdatedAt < threshold)
            .OrderBy(x => x.UpdatedAt)
            .Take(50)
            .ToListAsync(ct);

        if (stuck.Count == 0) return;
        var client = httpClientFactory.CreateClient("InventoryService");
        foreach (var order in stuck)
        {
            try
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    $"/internal/inventory/orders/{order.Id}/reservations");
                request.Headers.Add("X-Internal-Api-Key",
                    configuration["InternalApiKey"] ?? "development-inventory-internal-key-change-in-production");
                var response = await client.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning("Reconciliation could not query inventory for order {OrderId}: {Status}",
                        order.Id, response.StatusCode);
                    continue;
                }

                var reservations = await response.Content.ReadFromJsonAsync<List<InventoryReservation>>(cancellationToken: ct) ?? [];
                var active = reservations.Count(x => x.Status == "Reserved");
                var released = reservations.Count(x => x.Status == "Released");

                if (order.Status == "CancellationPending" && reservations.Count > 0 && released == reservations.Count)
                {
                    order.Status = "Cancelled";
                    order.UpdatedAt = DateTime.UtcNow;
                    db.OrderStatusHistory.Add(new OrderStatusHistoryEntity
                    {
                        Id = Guid.NewGuid(), OrderId = order.Id, PreviousStatus = "CancellationPending",
                        NewStatus = "Cancelled", Reason = "Reconciliation confirmed released inventory"
                    });
                }
                else if (order.Status == "Pending" && active > 0)
                {
                    foreach (var reservation in reservations.Where(x => x.Status == "Reserved"))
                    {
                        var item = await db.OrderItems.FirstOrDefaultAsync(
                            x => x.OrderId == order.Id && x.ProductId == reservation.ProductId, ct);
                        if (item is not null) item.InventoryReservationId = reservation.Id;
                    }
                    order.Status = "InventoryReserved";
                    order.UpdatedAt = DateTime.UtcNow;
                    db.OrderStatusHistory.Add(new OrderStatusHistoryEntity
                    {
                        Id = Guid.NewGuid(), OrderId = order.Id, PreviousStatus = "Pending",
                        NewStatus = "InventoryReserved", Reason = "Reconciliation found active reservations"
                    });
                }
                else if (order.Status == "Pending" && reservations.Count == 0)
                {
                    logger.LogWarning("Order {OrderId} remains Pending without inventory reply", order.Id);
                }
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Reconciliation failed for order {OrderId}", order.Id);
            }
        }
        await db.SaveChangesAsync(ct);
    }
}

namespace EnterpriseCommerce.Contracts;

public record OrderLineV1(Guid ProductId, int Quantity, decimal UnitPrice);

public record OrderPlacedV1(
    Guid EventId,
    Guid OrderId,
    Guid CustomerId,
    IReadOnlyList<OrderLineV1> Lines,
    DateTimeOffset OccurredAtUtc);

public record InventoryReservedV1(
    Guid EventId,
    Guid OrderId,
    IReadOnlyDictionary<Guid, Guid> ReservationIdsByProduct,
    DateTimeOffset OccurredAtUtc);

public record InventoryReservationRejectedV1(
    Guid EventId,
    Guid OrderId,
    string Reason,
    DateTimeOffset OccurredAtUtc);

public record OrderCancellationRequestedV1(
    Guid EventId,
    Guid OrderId,
    DateTimeOffset OccurredAtUtc);

public record InventoryReleasedV1(
    Guid EventId,
    Guid OrderId,
    DateTimeOffset OccurredAtUtc);

public record OrderReadyForPaymentV1(
    Guid EventId,
    Guid OrderId,
    Guid CustomerId,
    decimal Amount,
    string Currency,
    DateTimeOffset OccurredAtUtc);

public record PaymentRequestedV1(
    Guid EventId, Guid PaymentId, Guid OrderId,
    decimal Amount, string Currency, DateTimeOffset OccurredAtUtc);

public record PaymentSucceededV1(
    Guid EventId, Guid PaymentId, Guid OrderId,
    string ProviderPaymentId, DateTimeOffset OccurredAtUtc);

public record PaymentFailedV1(
    Guid EventId, Guid PaymentId, Guid OrderId,
    string ReasonCode, DateTimeOffset OccurredAtUtc);

public record PaymentRefundedV1(
    Guid EventId, Guid PaymentId, Guid OrderId,
    decimal Amount, DateTimeOffset OccurredAtUtc);

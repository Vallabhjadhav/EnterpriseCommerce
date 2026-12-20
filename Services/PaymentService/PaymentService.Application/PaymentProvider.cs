namespace PaymentService.Application;

public record CheckoutRequest(Guid PaymentId, long AmountMinor, string Currency);
public record CheckoutResult(string ProviderCheckoutId, string CheckoutUrl);

public interface IPaymentProvider
{
    Task<CheckoutResult> CreateCheckoutAsync(CheckoutRequest request, string idempotencyKey, CancellationToken cancellationToken);
    Task<bool> VerifyWebhookAsync(ReadOnlyMemory<byte> rawBody, string signature, CancellationToken cancellationToken);
    Task RefundAsync(string providerPaymentId, long amountMinor, string idempotencyKey, CancellationToken cancellationToken);
}

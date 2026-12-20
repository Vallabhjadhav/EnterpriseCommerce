using PaymentService.Application;

namespace PaymentService.Infrastructure.Providers;

public sealed class MockPaymentProvider : IPaymentProvider
{
    public Task<CheckoutResult> CreateCheckoutAsync(
        CheckoutRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken)
        => Task.FromResult(new CheckoutResult(
            $"mock_checkout_{request.PaymentId:N}",
            $"/payments/mock/{request.PaymentId}"));

    public Task<bool> VerifyWebhookAsync(
        ReadOnlyMemory<byte> rawBody,
        string signature,
        CancellationToken cancellationToken)
        => Task.FromResult(signature == "dev-only-test-signature");

    public Task RefundAsync(
        string providerPaymentId,
        long amountMinor,
        string idempotencyKey,
        CancellationToken cancellationToken)
        => Task.CompletedTask;
}

using System.Net.Http.Headers;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PaymentService.Application;

namespace PaymentService.Infrastructure.Providers;

public sealed class RazorpayPaymentProvider(
    IConfiguration configuration) : IPaymentProvider
{
    private readonly HttpClient _http = new();

    public async Task<CheckoutResult> CreateCheckoutAsync(
        CheckoutRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var keyId = configuration["Razorpay:KeyId"] ?? "";
        var keySecret = configuration["Razorpay:KeySecret"] ?? "";
        if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(keySecret))
            throw new InvalidOperationException("Razorpay test credentials are not configured.");

        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            "https://api.razorpay.com/v1/orders");
        var credential = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{keyId}:{keySecret}"));
        message.Headers.Authorization =
            new AuthenticationHeaderValue("Basic", credential);
        message.Content = JsonContent.Create(new
        {
            amount = request.AmountMinor,
            currency = request.Currency,
            receipt = request.PaymentId.ToString("N"),
            notes = new { paymentId = request.PaymentId.ToString(), idempotencyKey }
        });

        using var response = await _http.SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Razorpay order creation failed: {body}");
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var providerOrderId = root.GetProperty("id").GetString()
            ?? throw new InvalidOperationException("Razorpay did not return an order ID.");
        return new CheckoutResult(
            providerOrderId,
            $"/payments/razorpay/{request.PaymentId}");
    }

    public Task<bool> VerifyWebhookAsync(
        ReadOnlyMemory<byte> rawBody,
        string signature,
        CancellationToken cancellationToken)
    {
        var secret = configuration["Razorpay:WebhookSecret"] ?? "";
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(signature))
            return Task.FromResult(false);
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var actual = Convert.ToHexString(
            hmac.ComputeHash(rawBody.ToArray())).ToLowerInvariant();
        return Task.FromResult(
            CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(actual),
                Encoding.UTF8.GetBytes(signature.Trim().ToLowerInvariant())));
    }

    public async Task RefundAsync(
        string providerPaymentId,
        long amountMinor,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var keyId = configuration["Razorpay:KeyId"] ?? "";
        var keySecret = configuration["Razorpay:KeySecret"] ?? "";
        if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(keySecret))
            throw new InvalidOperationException("Razorpay test credentials are not configured.");

        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            $"https://api.razorpay.com/v1/payments/{providerPaymentId}/refund");
        var credential = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{keyId}:{keySecret}"));
        message.Headers.Authorization =
            new AuthenticationHeaderValue("Basic", credential);
        message.Content = JsonContent.Create(new
        {
            amount = amountMinor,
            notes = new { idempotencyKey }
        });
        using var response = await _http.SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Razorpay refund failed: {body}");
    }
}

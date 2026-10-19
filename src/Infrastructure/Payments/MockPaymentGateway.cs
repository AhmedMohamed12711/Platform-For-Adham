using Application.Common.Interfaces;
using Domain.Payments;

namespace Infrastructure.Payments;

/// <summary>
/// Mock payment gateway for development/testing.
/// Simulates instant payment success without external calls.
/// </summary>
public class MockPaymentGateway : IPaymentGateway
{
    public PaymentGateway GatewayType => PaymentGateway.Paymob;

    public Task<InitiatePaymentResult> InitiatePaymentAsync(
        Guid orderId,
        decimal amount,
        string customerEmail,
        string description,
        CancellationToken cancellationToken = default)
    {
        // In development, return a mock payment URL
        var gatewayRef = $"MOCK-{Guid.NewGuid():N}";
        var result = new InitiatePaymentResult(
            Succeeded: true,
            PaymentUrl: $"https://mock-gateway.dev/pay?ref={gatewayRef}&amount={amount}",
            PaymentKey: gatewayRef,
            GatewayRef: gatewayRef,
            Error: null
        );

        return Task.FromResult(result);
    }

    public Task<WebhookVerificationResult> VerifyWebhookAsync(
        string payload,
        string? signature,
        CancellationToken cancellationToken = default)
    {
        // Dev mock: signature must be present; fields are parsed from the JSON payload:
        // { "gatewayRef": "MOCK-...", "isPaid": true, "amountPaid": 149.99 }
        if (string.IsNullOrWhiteSpace(signature))
        {
            return Task.FromResult(new WebhookVerificationResult(
                IsValid: false, OrderId: Guid.Empty, GatewayRef: string.Empty,
                IsPaid: false, AmountPaid: 0, RawPayload: payload));
        }

        string gatewayRef = string.Empty;
        bool isPaid = true;
        decimal amountPaid = 0;

        try
        {
            var json = System.Text.Json.JsonDocument.Parse(payload);
            if (json.RootElement.TryGetProperty("gatewayRef", out var refProp))
                gatewayRef = refProp.GetString() ?? string.Empty;
            if (json.RootElement.TryGetProperty("isPaid", out var paidProp))
                isPaid = paidProp.ValueKind == System.Text.Json.JsonValueKind.True;
            if (json.RootElement.TryGetProperty("amountPaid", out var amountProp)
                && amountProp.TryGetDecimal(out var amount))
                amountPaid = amount;
        }
        catch (System.Text.Json.JsonException)
        {
            return Task.FromResult(new WebhookVerificationResult(
                IsValid: false, OrderId: Guid.Empty, GatewayRef: string.Empty,
                IsPaid: false, AmountPaid: 0, RawPayload: payload));
        }

        var result = new WebhookVerificationResult(
            IsValid: true,
            OrderId: Guid.Empty,
            GatewayRef: gatewayRef,
            IsPaid: isPaid,
            AmountPaid: amountPaid,
            RawPayload: payload);

        return Task.FromResult(result);
    }

    public Task<RefundResult> RefundAsync(
        string gatewayRef,
        decimal amount,
        CancellationToken cancellationToken = default)
    {
        var result = new RefundResult(
            Succeeded: true,
            RefundRef: $"REFUND-{Guid.NewGuid():N}",
            Error: null
        );

        return Task.FromResult(result);
    }
}

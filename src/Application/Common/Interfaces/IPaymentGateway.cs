using Domain.Payments;

namespace Application.Common.Interfaces;

/// <summary>
/// Gateway-first payment abstraction per SRS. 
/// Implementations: MockPaymentGateway (dev), PaymobPaymentGateway, StripePaymentGateway.
/// </summary>
public interface IPaymentGateway
{
    /// <summary>The gateway identifier.</summary>
    PaymentGateway GatewayType { get; }

    /// <summary>
    /// Initiate a payment session. Returns a payment URL or payment key 
    /// that the client redirects to.
    /// </summary>
    Task<InitiatePaymentResult> InitiatePaymentAsync(
        Guid orderId,
        decimal amount,
        string customerEmail,
        string description,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Verify the webhook callback payload + HMAC signature.
    /// Returns the parsed result if valid.
    /// </summary>
    Task<WebhookVerificationResult> VerifyWebhookAsync(
        string payload,
        string? signature,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Issue a refund for a previously paid payment.
    /// </summary>
    Task<RefundResult> RefundAsync(
        string gatewayRef,
        decimal amount,
        CancellationToken cancellationToken = default);
}

public record InitiatePaymentResult(
    bool Succeeded,
    string? PaymentUrl,
    string? PaymentKey,
    string? GatewayRef,
    string? Error);

public record WebhookVerificationResult(
    bool IsValid,
    Guid OrderId,
    string GatewayRef,
    bool IsPaid,
    decimal AmountPaid,
    string? RawPayload,
    string? EventId = null);  // Unique gateway event ID for idempotent dedup (e.g. PayPal webhook event ID)

public record RefundResult(
    bool Succeeded,
    string? RefundRef,
    string? Error);

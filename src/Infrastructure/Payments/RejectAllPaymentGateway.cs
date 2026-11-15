using Application.Common.Interfaces;
using Domain.Payments;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Payments;

/// <summary>
/// Fail-closed payment gateway used outside Development when no real adapter is configured.
/// Every initiation, verification and refund is rejected, so no order can be marked as paid.
/// </summary>
public class RejectAllPaymentGateway(ILogger<RejectAllPaymentGateway> logger) : IPaymentGateway
{
    public PaymentGateway GatewayType => PaymentGateway.Paymob;

    public Task<InitiatePaymentResult> InitiatePaymentAsync(
        Guid orderId,
        decimal amount,
        string customerEmail,
        string description,
        CancellationToken cancellationToken = default)
    {
        logger.LogWarning("Payment initiation rejected for order {OrderId}: no payment gateway is configured.", orderId);
        return Task.FromResult(new InitiatePaymentResult(false, null, null, null, "No payment gateway is configured."));
    }

    public Task<WebhookVerificationResult> VerifyWebhookAsync(
        string payload,
        string? signature,
        CancellationToken cancellationToken = default)
    {
        logger.LogWarning("Payment webhook rejected: no payment gateway is configured.");
        return Task.FromResult(new WebhookVerificationResult(false, Guid.Empty, string.Empty, false, 0m, null));
    }

    public Task<RefundResult> RefundAsync(
        string gatewayRef,
        decimal amount,
        CancellationToken cancellationToken = default)
    {
        logger.LogWarning("Refund rejected for gateway ref {GatewayRef}: no payment gateway is configured.", gatewayRef);
        return Task.FromResult(new RefundResult(false, null, "No payment gateway is configured."));
    }
}
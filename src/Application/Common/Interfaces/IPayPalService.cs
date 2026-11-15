namespace Application.Common.Interfaces;

public record PayPalOrderResult(
    bool Succeeded,
    string? PayPalOrderId,
    string? ApprovalUrl,
    decimal AmountInUsd,
    string? Error);

public record PayPalCaptureResult(
    bool Succeeded,
    string? PayPalOrderId,
    string? CaptureId,
    string? Status,
    decimal AmountCaptured,
    string? Error);

public interface IPayPalService
{
    Task<PayPalOrderResult> CreateOrderAsync(
        Guid orderId,
        decimal amountInEgp,
        string description,
        string? customReturnUrl = null,
        string? customCancelUrl = null,
        CancellationToken cancellationToken = default);

    Task<PayPalCaptureResult> CaptureOrderAsync(
        string payPalOrderId,
        CancellationToken cancellationToken = default);

    Task<bool> VerifyWebhookSignatureAsync(
        string requestBody,
        IDictionary<string, string> headers,
        CancellationToken cancellationToken = default);
}

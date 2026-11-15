using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Application.Common.Interfaces;
using Application.Payments.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Payments;

public class PayPalPaymentGateway : IPayPalService
{
    private readonly HttpClient _httpClient;
    private readonly PayPalSettings _settings;
    private readonly ILogger<PayPalPaymentGateway> _logger;

    private string? _cachedAccessToken;
    private DateTime _tokenExpiresAt = DateTime.MinValue;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    public PayPalPaymentGateway(
        HttpClient httpClient,
        IOptions<PayPalSettings> settings,
        ILogger<PayPalPaymentGateway> logger)
    {
        _httpClient = httpClient;
        _settings = settings.Value;
        _logger = logger;
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_cachedAccessToken) && DateTime.UtcNow < _tokenExpiresAt.AddMinutes(-5))
        {
            return _cachedAccessToken;
        }

        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (!string.IsNullOrEmpty(_cachedAccessToken) && DateTime.UtcNow < _tokenExpiresAt.AddMinutes(-5))
            {
                return _cachedAccessToken;
            }

            var pair = $"{_settings.ClientId}:{_settings.ClientSecret}";
            var authBytes = Encoding.UTF8.GetBytes(pair);
            var base64 = Convert.ToBase64String(authBytes);

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_settings.BaseUrl}/v1/oauth2/token");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", base64);
            request.Content = new StringContent("grant_type=client_credentials", Encoding.UTF8, "application/x-www-form-urlencoded");

            var response = await _httpClient.SendAsync(request, cancellationToken);
            var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Failed to obtain PayPal OAuth token. Status: {StatusCode}, Body: {Body}", response.StatusCode, responseJson);
                throw new InvalidOperationException($"PayPal authentication failed: {response.StatusCode}");
            }

            using var doc = JsonDocument.Parse(responseJson);
            _cachedAccessToken = doc.RootElement.GetProperty("access_token").GetString()
                ?? throw new InvalidOperationException("Missing access_token in PayPal auth response");

            var expiresInSeconds = doc.RootElement.TryGetProperty("expires_in", out var expProp)
                ? expProp.GetInt32()
                : 3600;

            _tokenExpiresAt = DateTime.UtcNow.AddSeconds(expiresInSeconds);
            return _cachedAccessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    public async Task<PayPalOrderResult> CreateOrderAsync(
        Guid orderId,
        decimal amountInEgp,
        string description,
        string? customReturnUrl = null,
        string? customCancelUrl = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var token = await GetAccessTokenAsync(cancellationToken);

            // Convert EGP to USD if configured, or use amount directly if already in target currency
            var rate = _settings.EgpToUsdRate > 0 ? _settings.EgpToUsdRate : 50.0m;
            var amountInUsd = Math.Round(amountInEgp / rate, 2);
            if (amountInUsd < 0.50m && amountInEgp > 0)
            {
                amountInUsd = 0.50m; // PayPal minimum charge
            }

            var returnUrl = !string.IsNullOrWhiteSpace(customReturnUrl)
                ? customReturnUrl
                : $"{_settings.ReturnUrl}?orderId={orderId}";

            var cancelUrl = !string.IsNullOrWhiteSpace(customCancelUrl)
                ? customCancelUrl
                : $"{_settings.CancelUrl}?orderId={orderId}";

            var payload = new
            {
                intent = "CAPTURE",
                purchase_units = new[]
                {
                    new
                    {
                        reference_id = orderId.ToString(),
                        description = description,
                        amount = new
                        {
                            currency_code = _settings.Currency,
                            value = amountInUsd.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                        }
                    }
                },
                application_context = new
                {
                    brand_name = "3D Learning Platform",
                    landing_page = "NO_PREFERENCE",
                    user_action = "PAY_NOW",
                    return_url = returnUrl,
                    cancel_url = cancelUrl
                }
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_settings.BaseUrl}/v2/checkout/orders");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            var response = await _httpClient.SendAsync(request, cancellationToken);
            var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("PayPal CreateOrder failed. Status: {StatusCode}, Body: {Body}", response.StatusCode, responseJson);
                return new PayPalOrderResult(false, null, null, amountInUsd, $"PayPal order creation failed: {response.StatusCode}");
            }

            using var doc = JsonDocument.Parse(responseJson);
            var payPalOrderId = doc.RootElement.GetProperty("id").GetString();

            string? approvalUrl = null;
            if (doc.RootElement.TryGetProperty("links", out var linksElement))
            {
                foreach (var link in linksElement.EnumerateArray())
                {
                    if (link.TryGetProperty("rel", out var relProp) && relProp.GetString() == "approve")
                    {
                        approvalUrl = link.GetProperty("href").GetString();
                        break;
                    }
                }
            }

            return new PayPalOrderResult(true, payPalOrderId, approvalUrl, amountInUsd, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception creating PayPal order for Order #{OrderId}", orderId);
            return new PayPalOrderResult(false, null, null, 0, ex.Message);
        }
    }

    public async Task<PayPalCaptureResult> CaptureOrderAsync(
        string payPalOrderId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var token = await GetAccessTokenAsync(cancellationToken);

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_settings.BaseUrl}/v2/checkout/orders/{payPalOrderId}/capture");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");

            var response = await _httpClient.SendAsync(request, cancellationToken);
            var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("PayPal CaptureOrder failed for {PayPalOrderId}. Status: {StatusCode}, Body: {Body}",
                    payPalOrderId, response.StatusCode, responseJson);
                return new PayPalCaptureResult(false, payPalOrderId, null, null, 0, $"PayPal capture failed: {response.StatusCode} - {responseJson}");
            }

            using var doc = JsonDocument.Parse(responseJson);
            var status = doc.RootElement.TryGetProperty("status", out var statusProp)
                ? statusProp.GetString()
                : null;

            string? captureId = null;
            decimal capturedAmount = 0;

            if (doc.RootElement.TryGetProperty("purchase_units", out var puElement) && puElement.GetArrayLength() > 0)
            {
                var firstPu = puElement[0];
                if (firstPu.TryGetProperty("payments", out var paymentsElement)
                    && paymentsElement.TryGetProperty("captures", out var capturesElement)
                    && capturesElement.GetArrayLength() > 0)
                {
                    var firstCapture = capturesElement[0];
                    if (firstCapture.TryGetProperty("id", out var capIdProp))
                    {
                        captureId = capIdProp.GetString();
                    }
                    if (firstCapture.TryGetProperty("amount", out var amountElement)
                        && amountElement.TryGetProperty("value", out var valProp)
                        && decimal.TryParse(valProp.GetString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var parsedVal))
                    {
                        capturedAmount = parsedVal;
                    }
                }
            }

            var isCompleted = string.Equals(status, "COMPLETED", StringComparison.OrdinalIgnoreCase);

            return new PayPalCaptureResult(
                Succeeded: isCompleted,
                PayPalOrderId: payPalOrderId,
                CaptureId: captureId ?? payPalOrderId,
                Status: status,
                AmountCaptured: capturedAmount,
                Error: isCompleted ? null : $"Payment status is {status}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception capturing PayPal order {PayPalOrderId}", payPalOrderId);
            return new PayPalCaptureResult(false, payPalOrderId, null, null, 0, ex.Message);
        }
    }

    public async Task<bool> VerifyWebhookSignatureAsync(
        string requestBody,
        IDictionary<string, string> headers,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_settings.WebhookId))
        {
            // SECURITY: WebhookId must be configured. Fail closed - never allow an unverified webhook.
            _logger.LogWarning("PayPal WebhookId is not configured. Webhook verification failed closed.");
            return false;
        }

        try
        {
            var token = await GetAccessTokenAsync(cancellationToken);

            headers.TryGetValue("paypal-auth-algo", out var authAlgo);
            headers.TryGetValue("paypal-cert-url", out var certUrl);
            headers.TryGetValue("paypal-transmission-id", out var transmissionId);
            headers.TryGetValue("paypal-transmission-sig", out var transmissionSig);
            headers.TryGetValue("paypal-transmission-time", out var transmissionTime);

            using var doc = JsonDocument.Parse(requestBody);

            var verifyPayload = new
            {
                auth_algo = authAlgo,
                cert_url = certUrl,
                transmission_id = transmissionId,
                transmission_sig = transmissionSig,
                transmission_time = transmissionTime,
                webhook_id = _settings.WebhookId,
                webhook_event = doc.RootElement
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_settings.BaseUrl}/v1/notifications/verify-webhook-signature");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = new StringContent(JsonSerializer.Serialize(verifyPayload), Encoding.UTF8, "application/json");

            var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);
            using var verifyDoc = JsonDocument.Parse(responseJson);

            if (verifyDoc.RootElement.TryGetProperty("verification_status", out var statusProp))
            {
                return string.Equals(statusProp.GetString(), "SUCCESS", StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error verifying PayPal webhook signature");
            return false;
        }
    }
}

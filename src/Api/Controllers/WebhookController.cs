using Application.Common.Interfaces;
using Application.Payments.Commands.PayPal;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/payments/webhook")]
public class WebhookController(ISender sender, IPayPalService payPalService, ILogger<WebhookController> logger) : ControllerBase
{
    /// <summary>PayPal webhook callback for automatic transaction capture and verification.</summary>
    [HttpPost("paypal")]
    public async Task<IActionResult> ProcessPayPalWebhook(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body);
        var body = await reader.ReadToEndAsync(ct);

        var headers = Request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value.ToString());

        var isValid = await payPalService.VerifyWebhookSignatureAsync(body, headers, ct);
        if (!isValid)
        {
            logger.LogWarning("Invalid PayPal webhook signature.");
            return BadRequest(new { message = "Invalid webhook signature." });
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var eventType = doc.RootElement.TryGetProperty("event_type", out var etProp)
                ? etProp.GetString()
                : null;
            var eventId = doc.RootElement.TryGetProperty("id", out var evIdProp)
                ? evIdProp.GetString()
                : null;

            logger.LogInformation("Received PayPal webhook event: {EventType}", eventType);

            if (eventType == "CHECKOUT.ORDER.APPROVED")
            {
                if (doc.RootElement.TryGetProperty("resource", out var res) && res.TryGetProperty("id", out var idProp))
                {
                    var payPalOrderId = idProp.GetString();
                    if (!string.IsNullOrWhiteSpace(payPalOrderId))
                    {
                        var result = await sender.Send(new CapturePayPalOrderCommand(payPalOrderId, null, eventId), ct);
                        logger.LogInformation("Auto-captured PayPal order from webhook: {Result}", result.Succeeded);
                    }
                }
            }
            else if (eventType == "PAYMENT.CAPTURE.COMPLETED")
            {
                logger.LogInformation("PayPal capture completed event processed.");
            }

            return Ok(new { status = "received" });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error processing PayPal webhook");
            return Ok(new { status = "error_handled" });
        }
    }

    /// <summary>Generic webhook for legacy gateways.</summary>
    [HttpPost("{gateway}")]
    public IActionResult ProcessWebhook(string gateway)
    {
        if (gateway.Equals("paypal", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Use /api/payments/webhook/paypal for PayPal webhooks.");
        }

        return StatusCode(StatusCodes.Status410Gone, new
        {
            message = "Online payment webhooks for this gateway are disabled."
        });
    }
}

using Application.Payments.Commands.Webhook;
using Domain.Payments;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/payments/webhook")]
public class WebhookController(ISender mediator) : ControllerBase
{
    /// <summary>
    /// Receive payment gateway callback (Paymob, Stripe, etc.)
    /// No authentication — secured by HMAC signature verification in handler.
    /// </summary>
    [HttpPost("{gateway}")]
    public async Task<IActionResult> ProcessWebhook(
        string gateway,
        [FromBody] object payload,
        [FromHeader(Name = "X-Signature")] string? signature = null)
    {
        if (!Enum.TryParse<PaymentGateway>(gateway, true, out var gatewayEnum))
        {
            return BadRequest(new { Message = $"Unknown payment gateway: {gateway}" });
        }

        var result = await mediator.Send(new ProcessWebhookCommand(
            gatewayEnum,
            payload?.ToString() ?? string.Empty,
            signature
        ));

        return result.Succeeded ? Ok(result) : BadRequest(result);
    }
}

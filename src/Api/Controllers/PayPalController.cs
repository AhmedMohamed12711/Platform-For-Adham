using Application.Payments.Commands.PayPal;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;

namespace Api.Controllers;

[ApiController]
[Route("api/payments/paypal")]
public class PayPalController(ISender sender) : ControllerBase
{
    private Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private string CurrentUserEmail =>
        User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;

    /// <summary>
    /// Creates a PayPal checkout order from current cart and returns the approval URL.
    /// </summary>
    [HttpPost("create-order")]
    [Authorize]
    [EnableRateLimiting("CheckoutLimiter")]
    public async Task<IActionResult> CreateOrder([FromBody] CreatePayPalOrderRequest? request, CancellationToken ct)
    {
        var command = new CreatePayPalOrderCommand(
            CurrentUserId,
            CurrentUserEmail,
            request?.ReturnUrl,
            request?.CancelUrl);

        var result = await sender.Send(command, ct);
        if (!result.Succeeded)
        {
            return BadRequest(new { errors = result.Errors, message = result.Message });
        }

        return Ok(new
        {
            orderId = result.OrderId,
            payPalOrderId = result.PayPalOrderId,
            approvalUrl = result.ApprovalUrl,
            totalAfterCoupon = result.TotalAfterCoupon,
            amountInUsd = result.AmountInUsd,
            message = result.Message
        });
    }

    /// <summary>
    /// Captures a PayPal order after student approval. Can be invoked as GET (redirect from PayPal) or POST (from frontend).
    /// </summary>
    [HttpGet("capture")]
    [AllowAnonymous]
    public async Task<IActionResult> CaptureOrderGet([FromQuery] string token, [FromQuery] Guid? orderId, CancellationToken ct)
    {
        // When PayPal redirects to return_url, the PayPal order ID is passed in the "token" query parameter
        var payPalOrderId = token;
        if (string.IsNullOrWhiteSpace(payPalOrderId))
        {
            return BadRequest(new { error = "PayPal token parameter is missing." });
        }

        var result = await sender.Send(new CapturePayPalOrderCommand(payPalOrderId, orderId), ct);
        if (!result.Succeeded)
        {
            return BadRequest(new { errors = result.Errors, message = result.Message });
        }

        return Ok(new
        {
            success = true,
            orderId = result.OrderId,
            payPalOrderId = result.PayPalOrderId,
            captureId = result.CaptureId,
            message = result.Message
        });
    }

    /// <summary>
    /// Captures a PayPal order via POST (e.g. from PayPal Smart Buttons / SPA frontend).
    /// </summary>
    [HttpPost("capture")]
    [Authorize]
    public async Task<IActionResult> CaptureOrderPost([FromBody] CapturePayPalOrderRequest request, CancellationToken ct)
    {
        var result = await sender.Send(new CapturePayPalOrderCommand(request.PayPalOrderId, request.OrderId), ct);
        if (!result.Succeeded)
        {
            return BadRequest(new { errors = result.Errors, message = result.Message });
        }

        return Ok(new
        {
            success = true,
            orderId = result.OrderId,
            payPalOrderId = result.PayPalOrderId,
            captureId = result.CaptureId,
            message = result.Message
        });
    }

    /// <summary>
    /// PayPal cancellation callback.
    /// </summary>
    [HttpGet("cancel")]
    [AllowAnonymous]
    public IActionResult CancelOrder([FromQuery] string? token, [FromQuery] Guid? orderId)
    {
        return Ok(new
        {
            status = "cancelled",
            message = "PayPal payment was cancelled by the user.",
            token,
            orderId
        });
    }
}

public record CreatePayPalOrderRequest(string? ReturnUrl, string? CancelUrl);
public record CapturePayPalOrderRequest(string PayPalOrderId, Guid? OrderId);

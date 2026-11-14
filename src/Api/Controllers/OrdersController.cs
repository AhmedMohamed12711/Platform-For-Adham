using Application.Payments.Commands.Checkout;
using Application.Payments.Commands.ManualPayment;
using Application.Payments.Commands.Refund;
using Application.Payments.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.IO;
using System.Security.Claims;

namespace Api.Controllers;

[ApiController]
[Route("api/orders")]
[Authorize]
public class OrdersController(ISender sender) : ControllerBase
{
    private Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private string CurrentUserEmail =>
        User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;

    /// <summary>Get InstaPay payment instructions and account details.</summary>
    [HttpGet("instapay-instructions")]
    [AllowAnonymous]
    public async Task<IActionResult> GetInstaPayInstructions(CancellationToken ct)
    {
        var instructions = await sender.Send(new GetPaymentInstructionsQuery(), ct);
        return Ok(instructions);
    }

    /// <summary>Checkout — creates an order from current cart, initiates payment.</summary>
    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout(CancellationToken ct)
    {
        var result = await sender.Send(new CheckoutOrderCommand(CurrentUserId, CurrentUserEmail), ct);
        if (!result.Succeeded)
            return BadRequest(new { errors = result.Errors });

        return Ok(new
        {
            orderId = result.OrderId,
            total = result.TotalAfterCoupon,
            message = result.Message,
            paymentUrl = result.PaymentUrl
        });
    }

    /// <summary>Submit payment receipt via JSON (image URL).</summary>
    [HttpPost("{id:guid}/receipt")]
    public async Task<IActionResult> SubmitReceipt(Guid id, [FromBody] SubmitReceiptJsonRequest req, CancellationToken ct)
    {
        var command = new SubmitPaymentReceiptCommand(id, CurrentUserId, req.SenderDetails, req.ReceiptImageUrl);
        var result = await sender.Send(command, ct);
        if (!result.Succeeded)
            return BadRequest(new { errors = result.Errors, message = result.Message });

        return Ok(result);
    }

    /// <summary>Submit payment receipt via direct image/file upload.</summary>
    [HttpPost("{id:guid}/receipt/upload")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> UploadReceipt(
        Guid id,
        [FromForm] SubmitReceiptUploadRequest req,
        [FromServices] IWebHostEnvironment env,
        CancellationToken ct)
    {
        if (req.File == null || req.File.Length == 0)
        {
            return BadRequest(new { errors = new[] { "Receipt file is required." } });
        }

        var ext = Path.GetExtension(req.File.FileName).ToLowerInvariant();
        var allowedExtensions = new[] { ".jpg", ".jpeg", ".png", ".webp", ".pdf" };
        if (!allowedExtensions.Contains(ext))
        {
            return BadRequest(new { errors = new[] { "Invalid file format. Allowed: JPG, PNG, WEBP, PDF." } });
        }

        if (req.File.Length > 10 * 1024 * 1024)
        {
            return BadRequest(new { errors = new[] { "File size exceeds 10MB limit." } });
        }

        var webRoot = env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        var uploadsDir = Path.Combine(webRoot, "uploads", "receipts");
        Directory.CreateDirectory(uploadsDir);

        var fileName = $"{Guid.NewGuid():N}{ext}";
        var filePath = Path.Combine(uploadsDir, fileName);

        await using (var stream = new FileStream(filePath, FileMode.Create))
        {
            await req.File.CopyToAsync(stream, ct);
        }

        var receiptImageUrl = $"/uploads/receipts/{fileName}";
        var command = new SubmitPaymentReceiptCommand(id, CurrentUserId, req.SenderDetails, receiptImageUrl);
        var result = await sender.Send(command, ct);

        if (!result.Succeeded)
            return BadRequest(new { errors = result.Errors, message = result.Message });

        return Ok(result);
    }

    /// <summary>Get all orders for the current student.</summary>
    [HttpGet]
    public async Task<IActionResult> GetMyOrders(CancellationToken ct)
    {
        var orders = await sender.Send(new GetMyOrdersQuery(CurrentUserId), ct);
        return Ok(orders);
    }

    /// <summary>Get a specific order by id.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetOrder(Guid id, CancellationToken ct)
    {
        var order = await sender.Send(new GetOrderByIdQuery(id, CurrentUserId), ct);
        return order == null ? NotFound() : Ok(order);
    }
}

// ─── Admin Orders ──────────────────────────────────────────────────────────────

[ApiController]
[Route("api/admin/orders")]
[Authorize(Roles = "Admin")]
public class AdminOrdersController(ISender sender) : ControllerBase
{
    /// <summary>List all orders (optionally filter by status, date range).</summary>
    [HttpGet]
    public async Task<IActionResult> GetAllOrders(
        [FromQuery] string? status,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        CancellationToken ct)
    {
        var query = new GetAllOrdersQuery(status, from, to);
        var orders = await sender.Send(query, ct);
        return Ok(orders);
    }

    /// <summary>List all orders awaiting payment verification.</summary>
    [HttpGet("pending-verification")]
    public async Task<IActionResult> GetPendingVerificationOrders(CancellationToken ct)
    {
        var orders = await sender.Send(new GetPendingManualPaymentsQuery(), ct);
        return Ok(orders);
    }

    /// <summary>Approve a pending manual payment, mark as Paid and grant enrollments.</summary>
    [HttpPost("{id:guid}/approve-payment")]
    public async Task<IActionResult> ApprovePayment(Guid id, CancellationToken ct)
    {
        var adminName = User.FindFirstValue(ClaimTypes.Email) ?? User.FindFirstValue("name") ?? "Admin";
        var result = await sender.Send(new ApproveManualPaymentCommand(id, adminName), ct);
        if (!result.Succeeded)
            return BadRequest(new { errors = result.Errors, message = result.Message });

        return Ok(new { message = result.Message });
    }

    /// <summary>Reject a manual payment with a reason.</summary>
    [HttpPost("{id:guid}/reject-payment")]
    public async Task<IActionResult> RejectPayment(Guid id, [FromBody] RejectPaymentRequest request, CancellationToken ct)
    {
        var adminName = User.FindFirstValue(ClaimTypes.Email) ?? User.FindFirstValue("name") ?? "Admin";
        var result = await sender.Send(new RejectManualPaymentCommand(id, request.Reason, adminName), ct);
        if (!result.Succeeded)
            return BadRequest(new { errors = result.Errors, message = result.Message });

        return Ok(new { message = result.Message });
    }

    /// <summary>Refund a paid order — revokes enrollments and issues gateway refund.</summary>
    [HttpPost("{id:guid}/refund")]
    public async Task<IActionResult> RefundOrder(Guid id, [FromBody] RefundOrderRequest request, CancellationToken ct)
    {
        var result = await sender.Send(new RefundOrderCommand(id, request.Reason), ct);
        if (!result.Succeeded)
            return BadRequest(new { errors = result.Errors });

        return Ok(new { message = result.Message });
    }
}

public record SubmitReceiptJsonRequest(string SenderDetails, string ReceiptImageUrl);

public class SubmitReceiptUploadRequest
{
    public string SenderDetails { get; set; } = string.Empty;
    public IFormFile File { get; set; } = null!;
}

public record RejectPaymentRequest(string Reason);
public record RefundOrderRequest(string Reason);

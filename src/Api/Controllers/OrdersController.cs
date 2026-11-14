using Application.Payments.Commands.Checkout;
using Application.Payments.Commands.ManualPayment;
using Application.Payments.Commands.Refund;
using Application.Payments.Queries;
using Application.Common.Interfaces;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.IO;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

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
            paymentMethod = "InstaPay",
            instructionsUrl = "/api/orders/instapay-instructions"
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

        if (!await HasExpectedReceiptSignatureAsync(req.File, ext, ct))
        {
            return BadRequest(new { errors = new[] { "The uploaded file content does not match its declared image or PDF format." } });
        }

        // Receipts contain personal payment data. Keep them outside wwwroot so
        // they can only be retrieved through the admin-only endpoint below.
        var contentRoot = env.ContentRootPath ?? Directory.GetCurrentDirectory();
        var receiptsDir = Path.Combine(contentRoot, "App_Data", "receipts");
        Directory.CreateDirectory(receiptsDir);
        var fileName = $"{Guid.NewGuid():N}{ext}";
        var filePath = Path.Combine(receiptsDir, fileName);

        try
        {
            await using (var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await req.File.CopyToAsync(stream, ct);
            }

            var command = new SubmitPaymentReceiptCommand(id, CurrentUserId, req.SenderDetails, $"receipt:{fileName}");
            var result = await sender.Send(command, ct);

            if (!result.Succeeded)
            {
                System.IO.File.Delete(filePath);
                return BadRequest(new { errors = result.Errors, message = result.Message });
            }

            return Ok(result);
        }
        catch
        {
            if (System.IO.File.Exists(filePath))
                System.IO.File.Delete(filePath);
            throw;
        }
    }

    private static async Task<bool> HasExpectedReceiptSignatureAsync(IFormFile file, string extension, CancellationToken ct)
    {
        var header = new byte[12];
        await using var stream = file.OpenReadStream();
        var count = await stream.ReadAsync(header.AsMemory(0, header.Length), ct);

        return extension switch
        {
            ".jpg" or ".jpeg" => count >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            ".png" => count >= 8 && header.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            ".webp" => count >= 12 && header.AsSpan(0, 4).SequenceEqual("RIFF"u8) && header.AsSpan(8, 4).SequenceEqual("WEBP"u8),
            ".pdf" => count >= 5 && header.AsSpan(0, 5).SequenceEqual("%PDF-"u8),
            _ => false
        };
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
public class AdminOrdersController(ISender sender, IPaymentsDbContext paymentsDb) : ControllerBase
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
        return Ok(orders.Select(order => order with
        {
            ReceiptImageUrl = order.ReceiptImageUrl?.StartsWith("receipt:", StringComparison.Ordinal) == true
                ? $"/api/admin/orders/{order.OrderId}/receipt-file"
                : order.ReceiptImageUrl
        }));
    }

    /// <summary>Return a private payment receipt to an administrator.</summary>
    [HttpGet("{id:guid}/receipt-file")]
    public async Task<IActionResult> GetReceiptFile(Guid id, [FromServices] IWebHostEnvironment env, CancellationToken ct)
    {
        var receiptReference = await paymentsDb.Payments
            .AsNoTracking()
            .Where(payment => payment.OrderId == id && payment.ReceiptImageUrl != null)
            .OrderByDescending(payment => payment.CreatedAt)
            .Select(payment => payment.ReceiptImageUrl)
            .FirstOrDefaultAsync(ct);

        if (string.IsNullOrWhiteSpace(receiptReference) || !receiptReference.StartsWith("receipt:", StringComparison.Ordinal))
            return NotFound();

        var fileName = Path.GetFileName(receiptReference["receipt:".Length..]);
        var filePath = Path.Combine(env.ContentRootPath ?? Directory.GetCurrentDirectory(), "App_Data", "receipts", fileName);
        if (!System.IO.File.Exists(filePath))
            return NotFound();

        var contentType = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".webp" => "image/webp",
            _ => "image/jpeg"
        };
        return PhysicalFile(filePath, contentType, enableRangeProcessing: true);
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

    /// <summary>Record a manual InstaPay refund and revoke enrollments.</summary>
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

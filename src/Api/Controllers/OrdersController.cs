using Application.Payments.Commands.ManualPayment;
using Application.Payments.Commands.PayPal;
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

    /// <summary>InstaPay manual payment instructions are retired; PayPal is the primary payment gateway.</summary>
    [HttpGet("instapay-instructions")]
    [AllowAnonymous]
    public IActionResult GetInstaPayInstructions()
    {
        return StatusCode(StatusCodes.Status410Gone, new
        {
            message = "Manual InstaPay payment is disabled. Please use PayPal checkout (/api/payments/paypal/create-order or /api/orders/checkout)."
        });
    }

    /// <summary>Checkout — creates an order from current cart and initiates PayPal payment (primary gateway).</summary>
    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout([FromBody] CheckoutPayPalRequest? request, CancellationToken ct)
    {
        var result = await sender.Send(
            new CreatePayPalOrderCommand(CurrentUserId, CurrentUserEmail, request?.ReturnUrl, request?.CancelUrl),
            ct);

        if (!result.Succeeded)
            return BadRequest(new { errors = result.Errors });

        return Ok(new
        {
            orderId = result.OrderId,
            payPalOrderId = result.PayPalOrderId,
            approvalUrl = result.ApprovalUrl,
            total = result.TotalAfterCoupon,
            amountInUsd = result.AmountInUsd,
            message = result.Message,
            paymentMethod = "PayPal"
        });
    }

    /// <summary>Manual receipt submission is retired. Payments are processed automatically via PayPal.</summary>
    [HttpPost("{id:guid}/receipt")]
    public IActionResult SubmitReceipt(Guid id)
    {
        return StatusCode(StatusCodes.Status410Gone, new
        {
            message = "Manual receipt submission is disabled. Please complete payment via PayPal."
        });
    }

    /// <summary>Manual receipt upload is retired. Payments are processed automatically via PayPal.</summary>
    [HttpPost("{id:guid}/receipt/upload")]
    public IActionResult UploadReceipt(Guid id)
    {
        return StatusCode(StatusCodes.Status410Gone, new
        {
            message = "Manual receipt upload is disabled. Please complete payment via PayPal."
        });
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

public record CheckoutPayPalRequest(string? ReturnUrl = null, string? CancelUrl = null);
public record RejectPaymentRequest(string Reason);
public record RefundOrderRequest(string Reason);

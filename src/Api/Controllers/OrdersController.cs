using Application.Payments.Commands.Checkout;
using Application.Payments.Commands.Refund;
using Application.Payments.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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

public record RefundOrderRequest(string Reason);

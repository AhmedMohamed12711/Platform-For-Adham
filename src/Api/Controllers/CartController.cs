using Application.Payments.Commands.AddToCart;
using Application.Payments.Commands.CartActions;
using Application.Payments.Commands.Checkout;
using Application.Payments.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace Api.Controllers;

[ApiController]
[Route("api/cart")]
[Authorize]
public class CartController(ISender sender) : ControllerBase
{
    private Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>Get the current student's cart.</summary>
    [HttpGet]
    public async Task<IActionResult> GetCart(CancellationToken ct)
    {
        var cart = await sender.Send(new GetMyCartQuery(CurrentUserId), ct);
        return cart == null ? Ok(new { items = Array.Empty<object>() }) : Ok(cart);
    }

    /// <summary>Add a course to the cart (only CourseId required — prices loaded server-side).</summary>
    [HttpPost("items")]
    public async Task<IActionResult> AddToCart([FromBody] AddToCartRequest req, CancellationToken ct)
    {
        var cartId = await sender.Send(new AddToCartCommand(CurrentUserId, req.CourseId), ct);
        return Ok(new { cartId });
    }

    /// <summary>Remove a course from the cart.</summary>
    [HttpDelete("items/{courseId:guid}")]
    public async Task<IActionResult> RemoveFromCart(Guid courseId, CancellationToken ct)
    {
        var removed = await sender.Send(new RemoveFromCartCommand(CurrentUserId, courseId), ct);
        return removed ? Ok(new { message = "Course removed from cart." }) : NotFound();
    }

    /// <summary>Apply a coupon code to the cart.</summary>
    [HttpPost("coupon")]
    public async Task<IActionResult> ApplyCoupon([FromBody] ApplyCouponRequest req, CancellationToken ct)
    {
        var result = await sender.Send(new ApplyCouponCommand(CurrentUserId, req.CouponCode), ct);
        if (!result.Succeeded)
            return BadRequest(new { error = result.Errors });
        return Ok(new { message = result.Message, discountAmount = result.DiscountAmount });
    }

    /// <summary>Remove applied coupon from cart.</summary>
    [HttpDelete("coupon")]
    public async Task<IActionResult> RemoveCoupon(CancellationToken ct)
    {
        var result = await sender.Send(new ApplyCouponCommand(CurrentUserId, string.Empty), ct);
        return Ok(new { message = "Coupon removed." });
    }
}

/// <summary>Only CourseId is required — prices are loaded server-side from Catalog.</summary>
public record AddToCartRequest(Guid CourseId);

public record ApplyCouponRequest(string CouponCode);

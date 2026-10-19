using Application.Common.Interfaces;
using Application.Common.Security;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Commands.CartActions;

// ─── Remove from Cart ──────────────────────────────────────────────────────────

public record RemoveFromCartCommand(Guid StudentId, Guid CourseId) : IRequest<bool>;

public class RemoveFromCartCommandValidator : AbstractValidator<RemoveFromCartCommand>
{
    public RemoveFromCartCommandValidator()
    {
        RuleFor(x => x.StudentId).NotEmpty();
        RuleFor(x => x.CourseId).NotEmpty();
    }
}

public class RemoveFromCartCommandHandler(IPaymentsDbContext dbContext, ICurrentUserService? currentUser = null)
    : IRequestHandler<RemoveFromCartCommand, bool>
{
    public async Task<bool> Handle(RemoveFromCartCommand request, CancellationToken cancellationToken)
    {
        var studentId = CurrentUserGuard.ResolveUserId(currentUser, request.StudentId, "student");
        var cart = await dbContext.Carts
            .Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.StudentId == studentId, cancellationToken);

        if (cart == null) return false;

        var item = cart.Items.FirstOrDefault(i => i.CourseId == request.CourseId);
        if (item == null) return false;

        cart.Items.Remove(item);
        cart.UpdatedAt = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

// ─── Apply Coupon ──────────────────────────────────────────────────────────────

public record ApplyCouponCommand(Guid StudentId, string CouponCode) : IRequest<ApplyCouponResult>;

public record ApplyCouponResult(bool Succeeded, string Message, decimal DiscountAmount, string? Errors);

public class ApplyCouponCommandValidator : AbstractValidator<ApplyCouponCommand>
{
    public ApplyCouponCommandValidator()
    {
        RuleFor(x => x.StudentId).NotEmpty();
        RuleFor(x => x.CouponCode).NotEmpty().MaximumLength(50);
    }
}

public class ApplyCouponCommandHandler(IPaymentsDbContext dbContext, ICurrentUserService? currentUser = null)
    : IRequestHandler<ApplyCouponCommand, ApplyCouponResult>
{
    public async Task<ApplyCouponResult> Handle(ApplyCouponCommand request, CancellationToken cancellationToken)
    {
        var studentId = CurrentUserGuard.ResolveUserId(currentUser, request.StudentId, "student");
        var cart = await dbContext.Carts
            .Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.StudentId == studentId, cancellationToken);

        if (cart == null || !cart.Items.Any())
            return new ApplyCouponResult(false, string.Empty, 0, "Cart is empty.");

        var coupon = await dbContext.Coupons
            .FirstOrDefaultAsync(c => c.Code == request.CouponCode.ToUpperInvariant(), cancellationToken);

        if (coupon == null || !coupon.IsValid(DateTime.UtcNow))
            return new ApplyCouponResult(false, string.Empty, 0, "Coupon code is invalid or expired.");

        var subTotal = cart.Items.Sum(i => i.EffectivePrice);
        var totalAfterCoupon = coupon.ApplyTo(subTotal);
        var discountAmount = subTotal - totalAfterCoupon;

        cart.CouponId = coupon.Id;
        cart.UpdatedAt = DateTime.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);

        return new ApplyCouponResult(
            true,
            $"Coupon '{coupon.Code}' applied. You save {discountAmount:C}!",
            discountAmount,
            null
        );
    }
}

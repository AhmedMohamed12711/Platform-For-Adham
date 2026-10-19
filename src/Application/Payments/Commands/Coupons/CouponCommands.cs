using Application.Common.Interfaces;
using Application.Payments.DTOs;
using Domain.Payments;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Commands.Coupons;

// ─── Create Coupon ────────────────────────────────────────────────────────────

public record CreateCouponCommand(
    string Code,
    DiscountType DiscountType,
    decimal Value,
    DateTime? ExpiryDate,
    int? MaxUses
) : IRequest<CouponDto>;

public class CreateCouponCommandValidator : AbstractValidator<CreateCouponCommand>
{
    public CreateCouponCommandValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(50)
            .Matches("^[A-Z0-9_-]+$").WithMessage("Coupon code must be uppercase alphanumeric.");
        RuleFor(x => x.Value).GreaterThan(0);
        RuleFor(x => x.Value).LessThanOrEqualTo(100)
            .When(x => x.DiscountType == DiscountType.Percentage)
            .WithMessage("Percentage discount cannot exceed 100.");
        RuleFor(x => x.ExpiryDate).GreaterThan(DateTime.UtcNow)
            .When(x => x.ExpiryDate.HasValue);
        RuleFor(x => x.MaxUses).GreaterThan(0).When(x => x.MaxUses.HasValue);
    }
}

public class CreateCouponCommandHandler(IPaymentsDbContext dbContext)
    : IRequestHandler<CreateCouponCommand, CouponDto>
{
    public async Task<CouponDto> Handle(CreateCouponCommand request, CancellationToken cancellationToken)
    {
        var code = request.Code.ToUpperInvariant();

        var exists = await dbContext.Coupons.AnyAsync(c => c.Code == code, cancellationToken);
        if (exists)
            throw new InvalidOperationException($"Coupon code '{code}' already exists.");

        var coupon = new Coupon
        {
            Code = code,
            DiscountType = request.DiscountType,
            Value = request.Value,
            ExpiryDate = request.ExpiryDate,
            MaxUses = request.MaxUses,
            IsActive = true
        };

        dbContext.Coupons.Add(coupon);
        await dbContext.SaveChangesAsync(cancellationToken);

        return ToDto(coupon);
    }

    private static CouponDto ToDto(Coupon c) =>
        new(c.Id, c.Code, c.DiscountType, c.Value, c.ExpiryDate, c.MaxUses, c.UsedCount, c.IsActive);
}

// ─── Toggle Coupon Active State ───────────────────────────────────────────────

public record ToggleCouponCommand(Guid CouponId, bool IsActive) : IRequest<bool>;

public class ToggleCouponCommandValidator : AbstractValidator<ToggleCouponCommand>
{
    public ToggleCouponCommandValidator()
    {
        RuleFor(x => x.CouponId).NotEmpty();
    }
}

public class ToggleCouponCommandHandler(IPaymentsDbContext dbContext)
    : IRequestHandler<ToggleCouponCommand, bool>
{
    public async Task<bool> Handle(ToggleCouponCommand request, CancellationToken cancellationToken)
    {
        var coupon = await dbContext.Coupons.FindAsync([request.CouponId], cancellationToken);
        if (coupon == null) return false;

        coupon.IsActive = request.IsActive;
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

// ─── Delete Coupon ────────────────────────────────────────────────────────────

public record DeleteCouponCommand(Guid CouponId) : IRequest<bool>;

public class DeleteCouponCommandValidator : AbstractValidator<DeleteCouponCommand>
{
    public DeleteCouponCommandValidator()
    {
        RuleFor(x => x.CouponId).NotEmpty();
    }
}

public class DeleteCouponCommandHandler(IPaymentsDbContext dbContext)
    : IRequestHandler<DeleteCouponCommand, bool>
{
    public async Task<bool> Handle(DeleteCouponCommand request, CancellationToken cancellationToken)
    {
        var coupon = await dbContext.Coupons.FindAsync([request.CouponId], cancellationToken);
        if (coupon == null) return false;

        dbContext.Coupons.Remove(coupon);
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

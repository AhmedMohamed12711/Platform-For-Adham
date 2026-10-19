using Application.Common.Interfaces;
using Application.Payments.DTOs;
using Domain.Payments;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Queries;

// ─── Get My Cart ───────────────────────────────────────────────────────────────

public record GetMyCartQuery(Guid StudentId) : IRequest<CartDto?>;

public class GetMyCartQueryHandler(IPaymentsDbContext dbContext)
    : IRequestHandler<GetMyCartQuery, CartDto?>
{
    public async Task<CartDto?> Handle(GetMyCartQuery request, CancellationToken cancellationToken)
    {
        var cart = await dbContext.Carts
            .Include(c => c.Items)
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.StudentId == request.StudentId, cancellationToken);

        if (cart == null) return null;

        var subTotal = cart.Items.Sum(i => i.EffectivePrice);
        decimal discountAmount = 0;
        var total = subTotal;

        if (cart.CouponId.HasValue)
        {
            var coupon = await dbContext.Coupons.FindAsync([cart.CouponId.Value], cancellationToken);
            if (coupon != null && coupon.IsValid(DateTime.UtcNow))
            {
                total = coupon.ApplyTo(subTotal);
                discountAmount = subTotal - total;
            }
        }

        var items = cart.Items.Select(i => new CartItemDto(
            i.Id, i.CourseId, i.CourseTitle, i.CourseSlug,
            i.CourseThumbnailUrl, i.InstructorName, i.Price,
            i.DiscountPrice, i.EffectivePrice
        )).ToList();

        return new CartDto(cart.Id, cart.StudentId, cart.CouponId, items, subTotal, discountAmount, total);
    }
}

// ─── Get My Orders ─────────────────────────────────────────────────────────────

public record GetMyOrdersQuery(Guid StudentId) : IRequest<IReadOnlyList<OrderSummaryDto>>;

public class GetMyOrdersQueryHandler(IPaymentsDbContext dbContext)
    : IRequestHandler<GetMyOrdersQuery, IReadOnlyList<OrderSummaryDto>>
{
    public async Task<IReadOnlyList<OrderSummaryDto>> Handle(GetMyOrdersQuery request, CancellationToken cancellationToken)
    {
        var orders = await dbContext.Orders
            .Include(o => o.Items)
            .AsNoTracking()
            .Where(o => o.StudentId == request.StudentId)
            .OrderByDescending(o => o.CreatedAt)
            .ToListAsync(cancellationToken);

        return orders.Select(ToDto).ToList();
    }

    private static OrderSummaryDto ToDto(Domain.Payments.Order o) =>
        new(o.Id, o.StudentId, o.Status, o.TotalBeforeDiscount, o.TotalAfterCoupon,
            o.CouponCode, o.CouponDiscountAmount, o.CreatedAt, o.PaidAt,
            o.Items.Select(i => new OrderItemDto(i.Id, i.CourseId, i.CourseTitle, i.CourseSlug, i.InstructorName, i.UnitPrice)).ToList());
}

// ─── Get Order By Id ──────────────────────────────────────────────────────────

public record GetOrderByIdQuery(Guid OrderId, Guid StudentId) : IRequest<OrderSummaryDto?>;

public class GetOrderByIdQueryHandler(IPaymentsDbContext dbContext)
    : IRequestHandler<GetOrderByIdQuery, OrderSummaryDto?>
{
    public async Task<OrderSummaryDto?> Handle(GetOrderByIdQuery request, CancellationToken cancellationToken)
    {
        var order = await dbContext.Orders
            .Include(o => o.Items)
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == request.OrderId && o.StudentId == request.StudentId, cancellationToken);

        if (order == null) return null;

        return new OrderSummaryDto(
            order.Id, order.StudentId, order.Status,
            order.TotalBeforeDiscount, order.TotalAfterCoupon,
            order.CouponCode, order.CouponDiscountAmount,
            order.CreatedAt, order.PaidAt,
            order.Items.Select(i => new OrderItemDto(i.Id, i.CourseId, i.CourseTitle, i.CourseSlug, i.InstructorName, i.UnitPrice)).ToList()
        );
    }
}

// ─── Get All Coupons (Admin) ───────────────────────────────────────────────────

public record GetAllCouponsQuery : IRequest<IReadOnlyList<CouponDto>>;

public class GetAllCouponsQueryHandler(IPaymentsDbContext dbContext)
    : IRequestHandler<GetAllCouponsQuery, IReadOnlyList<CouponDto>>
{
    public async Task<IReadOnlyList<CouponDto>> Handle(GetAllCouponsQuery request, CancellationToken cancellationToken)
    {
        return await dbContext.Coupons
            .AsNoTracking()
            .Select(c => new CouponDto(c.Id, c.Code, c.DiscountType, c.Value, c.ExpiryDate, c.MaxUses, c.UsedCount, c.IsActive))
            .ToListAsync(cancellationToken);
    }
}

// ─── Get All Orders (Admin) ────────────────────────────────────────────────────

public record GetAllOrdersQuery(string? Status, DateTime? From, DateTime? To) : IRequest<IReadOnlyList<OrderSummaryDto>>;

public class GetAllOrdersQueryHandler(IPaymentsDbContext dbContext)
    : IRequestHandler<GetAllOrdersQuery, IReadOnlyList<OrderSummaryDto>>
{
    public async Task<IReadOnlyList<OrderSummaryDto>> Handle(GetAllOrdersQuery request, CancellationToken cancellationToken)
    {
        var query = dbContext.Orders
            .Include(o => o.Items)
            .AsNoTracking()
            .AsQueryable();

        if (!string.IsNullOrEmpty(request.Status) && Enum.TryParse<OrderStatus>(request.Status, true, out var status))
        {
            query = query.Where(o => o.Status == status);
        }

        if (request.From.HasValue)
            query = query.Where(o => o.CreatedAt >= request.From.Value);

        if (request.To.HasValue)
            query = query.Where(o => o.CreatedAt <= request.To.Value);

        var orders = await query
            .OrderByDescending(o => o.CreatedAt)
            .ToListAsync(cancellationToken);

        return orders.Select(o => new OrderSummaryDto(
            o.Id, o.StudentId, o.Status,
            o.TotalBeforeDiscount, o.TotalAfterCoupon,
            o.CouponCode, o.CouponDiscountAmount,
            o.CreatedAt, o.PaidAt,
            o.Items.Select(i => new OrderItemDto(i.Id, i.CourseId, i.CourseTitle, i.CourseSlug, i.InstructorName, i.UnitPrice)).ToList()
        )).ToList();
    }
}

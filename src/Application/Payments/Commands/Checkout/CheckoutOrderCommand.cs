using Application.Common.Interfaces;
using Application.Common.Security;
using Domain.Learning;
using Domain.Payments;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Commands.Checkout;

public record CheckoutOrderCommand(Guid StudentId, string StudentEmail) : IRequest<CheckoutOrderResult>;

public record CheckoutOrderResult(
    bool Succeeded,
    Guid? OrderId,
    decimal TotalAfterCoupon,
    string Message,
    string? PaymentUrl,
    IReadOnlyList<string> Errors
)
{
    public static CheckoutOrderResult Success(Guid orderId, decimal total, string msg, string? paymentUrl = null) =>
        new(true, orderId, total, msg, paymentUrl, []);
    public static CheckoutOrderResult Failure(string error) =>
        new(false, null, 0, string.Empty, null, [error]);
}

public class CheckoutOrderCommandValidator : AbstractValidator<CheckoutOrderCommand>
{
    public CheckoutOrderCommandValidator()
    {
        RuleFor(x => x.StudentId).NotEmpty();
        RuleFor(x => x.StudentEmail).NotEmpty().EmailAddress();
    }
}

public class CheckoutOrderCommandHandler(
    IPaymentsDbContext paymentsDbContext,
    ILearningDbContext learningDbContext,
    ICatalogDbContext catalogDbContext,
    IPaymentGateway paymentGateway,
    ICurrentUserService? currentUser = null)
    : IRequestHandler<CheckoutOrderCommand, CheckoutOrderResult>
{
    public async Task<CheckoutOrderResult> Handle(CheckoutOrderCommand request, CancellationToken cancellationToken)
    {
        var studentId = CurrentUserGuard.ResolveUserId(currentUser, request.StudentId, "student");

        var cart = await paymentsDbContext.Carts
            .Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.StudentId == studentId, cancellationToken);

        if (cart == null || !cart.Items.Any())
            return CheckoutOrderResult.Failure("Your cart is empty.");

        // Already enrolled check
        var courseIds = cart.Items.Select(i => i.CourseId).ToList();
        var alreadyEnrolled = await learningDbContext.Enrollments
            .Where(e => e.StudentId == studentId && courseIds.Contains(e.CourseId))
            .Select(e => e.CourseId)
            .ToListAsync(cancellationToken);

        if (alreadyEnrolled.Any())
        {
            var titles = cart.Items
                .Where(i => alreadyEnrolled.Contains(i.CourseId))
                .Select(i => i.CourseTitle);
            return CheckoutOrderResult.Failure($"You are already enrolled in: {string.Join(", ", titles)}. Please remove them from your cart.");
        }

        // Re-read current prices from Catalog (never trust stale cart prices)
        var catalogCourses = await catalogDbContext.Courses
            .AsNoTracking()
            .Where(c => courseIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        // Validate all courses still Published
        foreach (var item in cart.Items)
        {
            if (!catalogCourses.TryGetValue(item.CourseId, out var catCourse))
                return CheckoutOrderResult.Failure($"Course '{item.CourseTitle}' no longer exists.");
            if (catCourse.Status != Domain.Catalog.CourseStatus.Published)
                return CheckoutOrderResult.Failure($"Course '{catCourse.Title}' is no longer available for purchase.");
        }

        // Calculate totals using server-side Catalog prices
        decimal subTotal = 0;
        foreach (var item in cart.Items)
        {
            var catCourse = catalogCourses[item.CourseId];
            subTotal += catCourse.DiscountPrice ?? catCourse.Price;
        }
        var totalAfterCoupon = subTotal;
        decimal discountAmount = 0;
        Coupon? coupon = null;
        string? couponCode = null;

        if (cart.CouponId.HasValue)
        {
            coupon = await paymentsDbContext.Coupons.FindAsync([cart.CouponId.Value], cancellationToken);
            if (coupon == null)
            {
                return CheckoutOrderResult.Failure("Applied coupon no longer exists.");
            }

            var invalidReason = coupon.GetInvalidReason(DateTime.UtcNow);
            if (invalidReason != null)
            {
                return CheckoutOrderResult.Failure(invalidReason);
            }

            totalAfterCoupon = coupon.ApplyTo(subTotal);
            discountAmount = subTotal - totalAfterCoupon;
            couponCode = coupon.Code;
            coupon.UsedCount++;
        }

        // Create Order (Pending — not Paid yet)
        var order = new Order
        {
            StudentId = studentId,
            StudentEmail = request.StudentEmail,
            Status = OrderStatus.Pending,
            TotalBeforeDiscount = subTotal,
            TotalAfterCoupon = totalAfterCoupon,
            CouponId = cart.CouponId,
            CouponCode = couponCode,
            CouponDiscountAmount = discountAmount,
            CreatedAt = DateTime.UtcNow
        };

        foreach (var item in cart.Items)
        {
            var catCourse = catalogCourses[item.CourseId];
            order.Items.Add(new OrderItem
            {
                CourseId = item.CourseId,
                CourseTitle = catCourse.Title,
                CourseSlug = catCourse.Slug,
                InstructorName = catCourse.InstructorName,
                UnitPrice = catCourse.DiscountPrice ?? catCourse.Price
            });
        }

        paymentsDbContext.Orders.Add(order);
        var saved = await TrySaveOrderWithCouponRetryAsync(coupon, subTotal, order, cancellationToken);
        if (!saved.Succeeded)
        {
            return saved;
        }
        totalAfterCoupon = order.TotalAfterCoupon;
        discountAmount = order.CouponDiscountAmount;

        // ─── Initiate Payment via Gateway ──────────────────────────────────────
        var courseNames = string.Join(", ", cart.Items.Select(i => i.CourseTitle));
        var paymentResult = await paymentGateway.InitiatePaymentAsync(
            order.Id, totalAfterCoupon, request.StudentEmail,
            $"3D Learning Platform - {courseNames}", cancellationToken);

        if (!paymentResult.Succeeded)
        {
            order.Status = OrderStatus.Failed;
            await paymentsDbContext.SaveChangesAsync(cancellationToken);
            return CheckoutOrderResult.Failure($"Payment initiation failed: {paymentResult.Error}");
        }

        // Create Payment record
        var payment = new Payment
        {
            OrderId = order.Id,
            Gateway = paymentGateway.GatewayType,
            GatewayRef = paymentResult.GatewayRef,
            Amount = totalAfterCoupon,
            Status = PaymentStatus.Pending,
            IdempotencyKey = $"{order.Id}-{paymentGateway.GatewayType}"
        };

        paymentsDbContext.Payments.Add(payment);
        await paymentsDbContext.SaveChangesAsync(cancellationToken);

        // ─── For free orders (total = 0), auto-complete ─────────────────────────
        if (totalAfterCoupon <= 0)
        {
            order.Status = OrderStatus.Paid;
            order.PaidAt = DateTime.UtcNow;
            payment.Status = PaymentStatus.Succeeded;
            payment.ProcessedAt = DateTime.UtcNow;

            await GrantEnrollmentsAsync(order, studentId, cancellationToken);

            // Clear cart
            paymentsDbContext.CartItems.RemoveRange(cart.Items.ToList());
            cart.CouponId = null;
            cart.UpdatedAt = DateTime.UtcNow;
            await paymentsDbContext.SaveChangesAsync(cancellationToken);

            return CheckoutOrderResult.Success(order.Id, 0, "Order completed! Courses are free with your coupon.");
        }

        // Clear cart after order creation
        paymentsDbContext.CartItems.RemoveRange(cart.Items.ToList());
        cart.CouponId = null;
        cart.UpdatedAt = DateTime.UtcNow;
        await paymentsDbContext.SaveChangesAsync(cancellationToken);

        return CheckoutOrderResult.Success(
            order.Id, totalAfterCoupon,
            "Order created. Complete payment to access your courses.",
            paymentResult.PaymentUrl);
    }

    /// <summary>Grants enrollments and updates enrolled count — shared by checkout (free) and webhook (paid).</summary>
    internal async Task GrantEnrollmentsAsync(Order order, Guid studentId, CancellationToken cancellationToken)
    {
        foreach (var item in order.Items)
        {
            var alreadyEnrolled = await learningDbContext.Enrollments
                .AnyAsync(e => e.StudentId == studentId && e.CourseId == item.CourseId, cancellationToken);

            if (!alreadyEnrolled)
            {
                learningDbContext.Enrollments.Add(new Enrollment
                {
                    StudentId = studentId,
                    CourseId = item.CourseId,
                    CourseTitle = item.CourseTitle,
                    CourseSlug = item.CourseSlug,
                    OrderId = order.Id,
                    Source = EnrollmentSource.Purchase,
                    GrantedAt = DateTime.UtcNow
                });
            }
        }

        await learningDbContext.SaveChangesAsync(cancellationToken);

        // Update EnrolledStudentsCount in Catalog
        var courseIds = order.Items.Select(i => i.CourseId).ToList();
        var coursesToUpdate = await catalogDbContext.Courses
            .Where(c => courseIds.Contains(c.Id))
            .ToListAsync(cancellationToken);

        foreach (var course in coursesToUpdate)
        {
            course.EnrolledStudentsCount++;
        }

        await catalogDbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<CheckoutOrderResult> TrySaveOrderWithCouponRetryAsync(
        Coupon? coupon,
        decimal subTotal,
        Order order,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await paymentsDbContext.SaveChangesAsync(cancellationToken);
                return CheckoutOrderResult.Success(order.Id, order.TotalAfterCoupon, "Order saved.");
            }
            catch (DbUpdateConcurrencyException ex) when (coupon != null && ex.Entries.Any(e => e.Entity is Coupon))
            {
                foreach (var entry in ex.Entries.Where(e => e.Entity is Coupon))
                {
                    await entry.ReloadAsync(cancellationToken);
                    var refreshedCoupon = (Coupon)entry.Entity;
                    var invalidReason = refreshedCoupon.GetInvalidReason(DateTime.UtcNow);
                    if (invalidReason != null)
                    {
                        return CheckoutOrderResult.Failure(invalidReason);
                    }

                    refreshedCoupon.UsedCount++;
                    order.TotalAfterCoupon = refreshedCoupon.ApplyTo(subTotal);
                    order.CouponDiscountAmount = subTotal - order.TotalAfterCoupon;
                    order.CouponCode = refreshedCoupon.Code;
                }

                if (attempt == 3)
                {
                    return CheckoutOrderResult.Failure("Coupon usage changed during checkout. Please try again.");
                }
            }
        }

        return CheckoutOrderResult.Failure("Could not complete checkout. Please try again.");
    }
}

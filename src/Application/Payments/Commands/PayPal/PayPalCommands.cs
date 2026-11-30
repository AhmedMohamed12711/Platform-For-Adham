using Application.Common.Interfaces;
using Application.Common.Security;
using Application.Payments.Services;
using Domain.Learning;
using Domain.Payments;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Application.Payments.Commands.PayPal;

public record CreatePayPalOrderCommand(
    Guid StudentId,
    string StudentEmail,
    string? ReturnUrl = null,
    string? CancelUrl = null) : IRequest<CreatePayPalOrderResult>;

public record CreatePayPalOrderResult(
    bool Succeeded,
    Guid? OrderId,
    string? PayPalOrderId,
    string? ApprovalUrl,
    decimal TotalAfterCoupon,
    decimal AmountInUsd,
    string Message,
    IReadOnlyList<string> Errors)
{
    public static CreatePayPalOrderResult Success(
        Guid orderId,
        string payPalOrderId,
        string approvalUrl,
        decimal totalAfterCoupon,
        decimal amountInUsd,
        string msg) =>
        new(true, orderId, payPalOrderId, approvalUrl, totalAfterCoupon, amountInUsd, msg, []);

    public static CreatePayPalOrderResult Failure(string error) =>
        new(false, null, null, null, 0, 0, string.Empty, [error]);
}

public class CreatePayPalOrderCommandValidator : AbstractValidator<CreatePayPalOrderCommand>
{
    public CreatePayPalOrderCommandValidator()
    {
        RuleFor(x => x.StudentId).NotEmpty();
        RuleFor(x => x.StudentEmail).NotEmpty().EmailAddress();
    }
}

public class CreatePayPalOrderCommandHandler(
    IPaymentsDbContext paymentsDbContext,
    ILearningDbContext learningDbContext,
    ICatalogDbContext catalogDbContext,
    IPayPalService payPalService,
    ICurrentUserService? currentUser = null,
    IEnrollmentService? enrollmentService = null)
    : IRequestHandler<CreatePayPalOrderCommand, CreatePayPalOrderResult>
{
    public async Task<CreatePayPalOrderResult> Handle(CreatePayPalOrderCommand request, CancellationToken cancellationToken)
    {
        var studentId = CurrentUserGuard.ResolveUserId(currentUser, request.StudentId, "student");

        var cart = await paymentsDbContext.Carts
            .Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.StudentId == studentId, cancellationToken);

        if (cart == null || !cart.Items.Any())
            return CreatePayPalOrderResult.Failure("Your cart is empty.");

        // Check if student is already enrolled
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
            return CreatePayPalOrderResult.Failure($"You are already enrolled in: {string.Join(", ", titles)}. Please remove them from your cart.");
        }

        // Validate published courses from Catalog
        var catalogCourses = await catalogDbContext.Courses
            .AsNoTracking()
            .Where(c => courseIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        foreach (var item in cart.Items)
        {
            if (!catalogCourses.TryGetValue(item.CourseId, out var catCourse))
                return CreatePayPalOrderResult.Failure($"Course '{item.CourseTitle}' no longer exists.");
            if (catCourse.Status != Domain.Catalog.CourseStatus.Published)
                return CreatePayPalOrderResult.Failure($"Course '{catCourse.Title}' is no longer available for purchase.");
        }

        // Compute subtotal from Catalog prices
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
                return CreatePayPalOrderResult.Failure("Applied coupon no longer exists.");

            var invalidReason = coupon.GetInvalidReason(DateTime.UtcNow);
            if (invalidReason != null)
                return CreatePayPalOrderResult.Failure(invalidReason);

            totalAfterCoupon = coupon.ApplyTo(subTotal);
            discountAmount = subTotal - totalAfterCoupon;
            couponCode = coupon.Code;
            coupon.UsedCount++;
        }

        // Build Order in memory first (nothing persisted yet)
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

        // If coupon made it completely free, complete atomically in one commit
        if (totalAfterCoupon <= 0)
        {
            order.Status = OrderStatus.Paid;
            order.PaidAt = DateTime.UtcNow;

            var freePayment = new Payment
            {
                OrderId = order.Id,
                Gateway = PaymentGateway.PayPal,
                Amount = 0,
                Status = PaymentStatus.Succeeded,
                ProcessedAt = DateTime.UtcNow,
                IdempotencyKey = $"{order.Id}-Free"
            };

            paymentsDbContext.Orders.Add(order);
            paymentsDbContext.Payments.Add(freePayment);

            var enrolSvc = enrollmentService ?? new EnrollmentService(learningDbContext, catalogDbContext, paymentsDbContext);
            await enrolSvc.GrantAsync(order, EnrollmentSource.CouponFree, clearCart: true, cancellationToken);

            var saved = await TrySaveWithCouponRetryAsync(coupon, subTotal, order, cancellationToken);
            if (!saved.Succeeded)
                return saved;

            await learningDbContext.SaveChangesAsync(cancellationToken);
            if (!catalogDbContext.Database.IsRelational())
                await catalogDbContext.SaveChangesAsync(cancellationToken);

            return CreatePayPalOrderResult.Success(
                order.Id, "FREE", string.Empty, 0, 0,
                "Order completed for free with applied coupon.");
        }

        // Call PayPal API BEFORE committing Order/Payment/Coupon/Cart to DB
        // If PayPal fails, zero rows are written and coupon usage is untouched.
        var payPalResult = await payPalService.CreateOrderAsync(
            order.Id,
            totalAfterCoupon,
            $"Payment for Order #{order.Id}",
            request.ReturnUrl,
            request.CancelUrl,
            cancellationToken);

        if (!payPalResult.Succeeded || string.IsNullOrWhiteSpace(payPalResult.PayPalOrderId))
        {
            return CreatePayPalOrderResult.Failure(payPalResult.Error ?? "Failed to initialize PayPal order.");
        }

        var payment = new Payment
        {
            OrderId = order.Id,
            Gateway = PaymentGateway.PayPal,
            GatewayRef = payPalResult.PayPalOrderId,
            Amount = totalAfterCoupon,
            Status = PaymentStatus.Pending,
            IdempotencyKey = $"{order.Id}-{PaymentGateway.PayPal}-{payPalResult.PayPalOrderId}"
        };

        paymentsDbContext.Orders.Add(order);
        paymentsDbContext.Payments.Add(payment);
        paymentsDbContext.CartItems.RemoveRange(cart.Items.ToList());
        cart.CouponId = null;
        cart.UpdatedAt = DateTime.UtcNow;

        var commitResult = await TrySaveWithCouponRetryAsync(coupon, subTotal, order, cancellationToken);
        if (!commitResult.Succeeded)
        {
            return commitResult;
        }

        return CreatePayPalOrderResult.Success(
            order.Id,
            payPalResult.PayPalOrderId,
            payPalResult.ApprovalUrl ?? string.Empty,
            totalAfterCoupon,
            payPalResult.AmountInUsd,
            "PayPal order created successfully. Please redirect the student to the approval URL.");
    }

    private async Task<CreatePayPalOrderResult> TrySaveWithCouponRetryAsync(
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
                return CreatePayPalOrderResult.Success(order.Id, string.Empty, string.Empty, order.TotalAfterCoupon, 0, "Saved.");
            }
            catch (DbUpdateConcurrencyException ex) when (coupon != null && ex.Entries.Any(e => e.Entity is Coupon))
            {
                foreach (var entry in ex.Entries.Where(e => e.Entity is Coupon))
                {
                    await entry.ReloadAsync(cancellationToken);
                    var refreshedCoupon = (Coupon)entry.Entity;
                    var invalidReason = refreshedCoupon.GetInvalidReason(DateTime.UtcNow);
                    if (invalidReason != null)
                        return CreatePayPalOrderResult.Failure(invalidReason);

                    refreshedCoupon.UsedCount++;
                    order.TotalAfterCoupon = refreshedCoupon.ApplyTo(subTotal);
                    order.CouponDiscountAmount = subTotal - order.TotalAfterCoupon;
                    order.CouponCode = refreshedCoupon.Code;
                }

                if (attempt == 3)
                    return CreatePayPalOrderResult.Failure("Coupon usage changed during checkout. Please try again.");
            }
        }

        return CreatePayPalOrderResult.Failure("Could not complete checkout. Please try again.");
    }
}

public record CapturePayPalOrderCommand(string PayPalOrderId, Guid? OrderId = null, string? WebhookEventId = null)
    : IRequest<CapturePayPalOrderResult>;

public record CapturePayPalOrderResult(
    bool Succeeded,
    Guid? OrderId,
    string? PayPalOrderId,
    string? CaptureId,
    string Message,
    IReadOnlyList<string> Errors)
{
    public static CapturePayPalOrderResult Success(Guid orderId, string payPalOrderId, string captureId, string msg) =>
        new(true, orderId, payPalOrderId, captureId, msg, []);

    public static CapturePayPalOrderResult Failure(string error) =>
        new(false, null, null, null, string.Empty, [error]);
}

public class CapturePayPalOrderCommandValidator : AbstractValidator<CapturePayPalOrderCommand>
{
    public CapturePayPalOrderCommandValidator()
    {
        RuleFor(x => x.PayPalOrderId).NotEmpty();
    }
}

public class CapturePayPalOrderCommandHandler(
    IPaymentsDbContext paymentsDb,
    ILearningDbContext learningDb,
    ICatalogDbContext catalogDb,
    IPayPalService payPalService,
    IEnrollmentService? enrollmentService = null,
    ILogger<CapturePayPalOrderCommandHandler>? logger = null)
    : IRequestHandler<CapturePayPalOrderCommand, CapturePayPalOrderResult>
{
    public async Task<CapturePayPalOrderResult> Handle(CapturePayPalOrderCommand request, CancellationToken cancellationToken)
    {
        // Find payment by GatewayRef (PayPalOrderId)
        var payment = await paymentsDb.Payments
            .Include(p => p.Order)
            .ThenInclude(o => o.Items)
            .FirstOrDefaultAsync(p => p.GatewayRef == request.PayPalOrderId && p.Gateway == PaymentGateway.PayPal, cancellationToken);

        if (payment == null && request.OrderId.HasValue)
        {
            payment = await paymentsDb.Payments
                .Include(p => p.Order)
                .ThenInclude(o => o.Items)
                .FirstOrDefaultAsync(p => p.OrderId == request.OrderId.Value && p.Gateway == PaymentGateway.PayPal, cancellationToken);
        }

        if (payment == null || payment.Order == null)
        {
            return CapturePayPalOrderResult.Failure($"PayPal payment with reference '{request.PayPalOrderId}' was not found.");
        }

        var order = payment.Order;

        // Webhook de-duplication: the same PayPal event must never be processed twice
        if (!string.IsNullOrWhiteSpace(request.WebhookEventId))
        {
            var eventSeen = await paymentsDb.Payments
                .AnyAsync(p => p.GatewayEventId == request.WebhookEventId, cancellationToken);
            if (eventSeen)
            {
                return CapturePayPalOrderResult.Success(
                    order.Id, request.PayPalOrderId, payment.GatewayRef ?? string.Empty,
                    "Duplicate webhook event ignored (idempotent).");
            }
        }

        // Idempotency: already paid
        if (order.Status == OrderStatus.Paid || payment.Status == PaymentStatus.Succeeded)
        {
            return CapturePayPalOrderResult.Success(
                order.Id, request.PayPalOrderId, payment.GatewayRef ?? string.Empty,
                "Payment was already captured and processed successfully.");
        }

        // Prevent status regression from terminal states
        if (order.Status == OrderStatus.Cancelled || order.Status == OrderStatus.Failed || order.Status == OrderStatus.Refunded)
        {
            return CapturePayPalOrderResult.Failure(
                $"Order is in terminal state '{order.Status}' and cannot be captured.");
        }

        // Call PayPal Capture API
        var captureResult = await payPalService.CaptureOrderAsync(request.PayPalOrderId, cancellationToken);
        if (!captureResult.Succeeded)
        {
            payment.Status = PaymentStatus.Failed;
            order.Status = OrderStatus.Failed;
            payment.ProcessedAt = DateTime.UtcNow;
            await paymentsDb.SaveChangesAsync(cancellationToken);

            return CapturePayPalOrderResult.Failure(captureResult.Error ?? "PayPal payment capture failed.");
        }

        // Update payment & order
        order.Status = OrderStatus.Paid;
        order.PaidAt = DateTime.UtcNow;

        payment.Status = PaymentStatus.Succeeded;
        payment.ProcessedAt = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request.WebhookEventId))
        {
            payment.GatewayEventId = request.WebhookEventId;
        }
        if (!string.IsNullOrWhiteSpace(captureResult.CaptureId))
        {
            payment.GatewayRef = captureResult.CaptureId;
        }

        var isRelational = paymentsDb.Database.IsRelational() && paymentsDb.Database.CurrentTransaction is null;

        // Atomic commit across DbContexts
        var paymentsDatabase = paymentsDb.Database;
        try
        {
            if (isRelational)
            {
                await using var dbTx = await paymentsDatabase.BeginTransactionAsync(cancellationToken);
                try
                {
                    var sharedConnection = paymentsDatabase.GetDbConnection();
                    learningDb.Database.SetDbConnection(sharedConnection);
                    catalogDb.Database.SetDbConnection(sharedConnection);
                    await learningDb.Database.UseTransactionAsync(dbTx.GetDbTransaction(), cancellationToken);
                    await catalogDb.Database.UseTransactionAsync(dbTx.GetDbTransaction(), cancellationToken);

                    await paymentsDb.SaveChangesAsync(cancellationToken);

                    // Grant enrollments via service (handles idempotency + atomic EnrolledStudentsCount increment)
                    var enrolSvc = enrollmentService ?? new EnrollmentService(learningDb, catalogDb, paymentsDb);
                    await enrolSvc.GrantAsync(order, EnrollmentSource.Purchase, clearCart: false, cancellationToken);
                    await learningDb.SaveChangesAsync(cancellationToken);

                    await dbTx.CommitAsync(cancellationToken);
                }
                catch
                {
                    await dbTx.RollbackAsync(cancellationToken);
                    throw;
                }
            }
            else
            {
                // In-memory / test path
                await paymentsDb.SaveChangesAsync(cancellationToken);

                var enrolSvc = enrollmentService ?? new EnrollmentService(learningDb, catalogDb, paymentsDb);
                await enrolSvc.GrantAsync(order, EnrollmentSource.Purchase, clearCart: false, cancellationToken);
                await learningDb.SaveChangesAsync(cancellationToken);
                await catalogDb.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateException ex) when (PaymentConcurrencyHelper.IsGatewayEventIdUniqueViolation(ex))
        {
            (paymentsDb as DbContext)?.ChangeTracker.Clear();
            (learningDb as DbContext)?.ChangeTracker.Clear();
            (catalogDb as DbContext)?.ChangeTracker.Clear();

            logger?.LogInformation(
                ex,
                "Duplicate PayPal webhook event {WebhookEventId} ignored due to unique index race.",
                request.WebhookEventId);

            return CapturePayPalOrderResult.Success(
                order.Id, request.PayPalOrderId, payment.GatewayRef ?? string.Empty,
                "Duplicate webhook event ignored (idempotent).");
        }

        return CapturePayPalOrderResult.Success(
            order.Id,
            request.PayPalOrderId,
            captureResult.CaptureId ?? request.PayPalOrderId,
            "PayPal payment captured successfully and course enrollments have been activated.");
    }
}

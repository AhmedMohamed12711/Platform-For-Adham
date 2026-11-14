using Application.Common.Interfaces;
using Application.Common.Security;
using Application.Payments.DTOs;
using Application.Payments.Models;
using Domain.Learning;
using Domain.Payments;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Application.Payments.Commands.ManualPayment;

// ─── 1. Submit Receipt (Student) ───────────────────────────────────────────────

public record SubmitPaymentReceiptCommand(
    Guid OrderId,
    Guid StudentId,
    string SenderDetails,
    string ReceiptImageUrl
) : IRequest<SubmitReceiptResultDto>;

public class SubmitPaymentReceiptCommandValidator : AbstractValidator<SubmitPaymentReceiptCommand>
{
    public SubmitPaymentReceiptCommandValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.StudentId).NotEmpty();
        RuleFor(x => x.SenderDetails).NotEmpty().MaximumLength(300)
            .WithMessage("Sender details (phone number or account handle) are required.");
        RuleFor(x => x.ReceiptImageUrl).NotEmpty()
            .WithMessage("Receipt image is required.");
    }
}

public class SubmitPaymentReceiptCommandHandler(
    IPaymentsDbContext paymentsDb,
    ICurrentUserService? currentUser = null)
    : IRequestHandler<SubmitPaymentReceiptCommand, SubmitReceiptResultDto>
{
    public async Task<SubmitReceiptResultDto> Handle(
        SubmitPaymentReceiptCommand request,
        CancellationToken cancellationToken)
    {
        var studentId = CurrentUserGuard.ResolveUserId(currentUser, request.StudentId, "student", allowAdmin: true);

        var order = await paymentsDb.Orders
            .Include(o => o.Payments)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order == null)
        {
            return new SubmitReceiptResultDto(false, request.OrderId, "Order not found.", ["Order not found."]);
        }

        if (order.StudentId != studentId)
        {
            return new SubmitReceiptResultDto(false, request.OrderId, "You are not authorized to update this order.", ["Unauthorized"]);
        }

        if (order.Status == OrderStatus.Paid)
        {
            return new SubmitReceiptResultDto(false, request.OrderId, "Order is already paid.", ["Order already paid."]);
        }

        order.Status = OrderStatus.PendingVerification;

        var payment = order.Payments.FirstOrDefault(p => p.Gateway == PaymentGateway.InstaPay)
                      ?? order.Payments.FirstOrDefault(p => p.Status == PaymentStatus.Pending || p.Status == PaymentStatus.PendingVerification);

        if (payment == null)
        {
            payment = new Payment
            {
                OrderId = order.Id,
                Gateway = PaymentGateway.InstaPay,
                Amount = order.TotalAfterCoupon,
                Status = PaymentStatus.PendingVerification,
                CreatedAt = DateTime.UtcNow
            };
            paymentsDb.Payments.Add(payment);
        }
        else
        {
            payment.Gateway = PaymentGateway.InstaPay;
            payment.Status = PaymentStatus.PendingVerification;
        }

        payment.ReceiptImageUrl = request.ReceiptImageUrl;
        payment.SenderDetails = request.SenderDetails;

        await paymentsDb.SaveChangesAsync(cancellationToken);

        return new SubmitReceiptResultDto(
            true,
            order.Id,
            "Receipt submitted successfully! Your payment is currently under review by the administration.",
            []);
    }
}

// ─── 2. Approve Manual Payment (Admin) ─────────────────────────────────────────

public record ApproveManualPaymentCommand(
    Guid OrderId,
    string AdminIdentifier
) : IRequest<ManualPaymentActionResultDto>;

public record ManualPaymentActionResultDto(
    bool Succeeded,
    string Message,
    IReadOnlyList<string> Errors
);

public class ApproveManualPaymentCommandHandler(
    IPaymentsDbContext paymentsDb,
    ILearningDbContext learningDb,
    ICatalogDbContext catalogDb)
    : IRequestHandler<ApproveManualPaymentCommand, ManualPaymentActionResultDto>
{
    public async Task<ManualPaymentActionResultDto> Handle(
        ApproveManualPaymentCommand request,
        CancellationToken cancellationToken)
    {
        var order = await paymentsDb.Orders
            .Include(o => o.Items)
            .Include(o => o.Payments)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order == null)
        {
            return new ManualPaymentActionResultDto(false, "Order not found.", ["Order not found."]);
        }

        if (order.Status == OrderStatus.Paid)
        {
            return new ManualPaymentActionResultDto(true, "Order is already approved and paid.", []);
        }

        var payment = order.Payments.OrderByDescending(p => p.CreatedAt).FirstOrDefault();
        if (payment == null)
        {
            payment = new Payment
            {
                OrderId = order.Id,
                Gateway = PaymentGateway.InstaPay,
                Amount = order.TotalAfterCoupon,
                CreatedAt = DateTime.UtcNow
            };
            paymentsDb.Payments.Add(payment);
        }

        // Update Order & Payment
        order.Status = OrderStatus.Paid;
        order.PaidAt = DateTime.UtcNow;

        payment.Status = PaymentStatus.Succeeded;
        payment.ProcessedAt = DateTime.UtcNow;
        payment.VerifiedAt = DateTime.UtcNow;
        payment.VerifiedBy = request.AdminIdentifier;

        // Grant Enrollments
        foreach (var item in order.Items)
        {
            var alreadyEnrolled = await learningDb.Enrollments
                .AnyAsync(e => e.StudentId == order.StudentId && e.CourseId == item.CourseId, cancellationToken);

            if (!alreadyEnrolled)
            {
                learningDb.Enrollments.Add(new Enrollment
                {
                    StudentId = order.StudentId,
                    CourseId = item.CourseId,
                    CourseTitle = item.CourseTitle,
                    CourseSlug = item.CourseSlug,
                    OrderId = order.Id,
                    Source = EnrollmentSource.Purchase,
                    GrantedAt = DateTime.UtcNow
                });
            }
        }

        // Increment enrolled students count
        var courseIds = order.Items.Select(i => i.CourseId).ToList();
        var courses = await catalogDb.Courses
            .Where(c => courseIds.Contains(c.Id))
            .ToListAsync(cancellationToken);

        foreach (var course in courses)
        {
            course.EnrolledStudentsCount++;
        }

        // Clear student cart
        var cart = await paymentsDb.Carts
            .Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.StudentId == order.StudentId, cancellationToken);

        if (cart != null && cart.Items.Any())
        {
            paymentsDb.CartItems.RemoveRange(cart.Items);
            cart.CouponId = null;
            cart.UpdatedAt = DateTime.UtcNow;
        }

        // Shared transaction commit
        var paymentsDatabase = paymentsDb.Database;
        if (paymentsDatabase.IsRelational() && paymentsDatabase.CurrentTransaction is null)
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
                await learningDb.SaveChangesAsync(cancellationToken);
                await catalogDb.SaveChangesAsync(cancellationToken);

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
            await paymentsDb.SaveChangesAsync(cancellationToken);
            await learningDb.SaveChangesAsync(cancellationToken);
            await catalogDb.SaveChangesAsync(cancellationToken);
        }

        return new ManualPaymentActionResultDto(
            true,
            $"Order {order.Id} approved successfully. {order.Items.Count} enrollment(s) granted to student.",
            []);
    }
}

// ─── 3. Reject Manual Payment (Admin) ──────────────────────────────────────────

public record RejectManualPaymentCommand(
    Guid OrderId,
    string Reason,
    string AdminIdentifier
) : IRequest<ManualPaymentActionResultDto>;

public class RejectManualPaymentCommandHandler(IPaymentsDbContext paymentsDb)
    : IRequestHandler<RejectManualPaymentCommand, ManualPaymentActionResultDto>
{
    public async Task<ManualPaymentActionResultDto> Handle(
        RejectManualPaymentCommand request,
        CancellationToken cancellationToken)
    {
        var order = await paymentsDb.Orders
            .Include(o => o.Payments)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order == null)
        {
            return new ManualPaymentActionResultDto(false, "Order not found.", ["Order not found."]);
        }

        order.Status = OrderStatus.Failed;

        var payment = order.Payments.OrderByDescending(p => p.CreatedAt).FirstOrDefault();
        if (payment != null)
        {
            payment.Status = PaymentStatus.Failed;
            payment.AdminNotes = request.Reason;
            payment.VerifiedAt = DateTime.UtcNow;
            payment.VerifiedBy = request.AdminIdentifier;
            payment.ProcessedAt = DateTime.UtcNow;
        }

        await paymentsDb.SaveChangesAsync(cancellationToken);

        return new ManualPaymentActionResultDto(
            true,
            $"Order {order.Id} rejected. Reason: {request.Reason}",
            []);
    }
}

// ─── 4. Queries ────────────────────────────────────────────────────────────────

public record GetPendingManualPaymentsQuery : IRequest<IReadOnlyList<PendingManualPaymentDto>>;

public class GetPendingManualPaymentsQueryHandler(IPaymentsDbContext paymentsDb)
    : IRequestHandler<GetPendingManualPaymentsQuery, IReadOnlyList<PendingManualPaymentDto>>
{
    public async Task<IReadOnlyList<PendingManualPaymentDto>> Handle(
        GetPendingManualPaymentsQuery request,
        CancellationToken cancellationToken)
    {
        var orders = await paymentsDb.Orders
            .Include(o => o.Items)
            .Include(o => o.Payments)
            .AsNoTracking()
            .Where(o => o.Status == OrderStatus.PendingVerification)
            .OrderByDescending(o => o.CreatedAt)
            .ToListAsync(cancellationToken);

        var list = new List<PendingManualPaymentDto>();

        foreach (var order in orders)
        {
            var payment = order.Payments
                .OrderByDescending(p => p.CreatedAt)
                .FirstOrDefault();

            list.Add(new PendingManualPaymentDto(
                OrderId: order.Id,
                PaymentId: payment?.Id ?? Guid.Empty,
                StudentId: order.StudentId,
                StudentEmail: order.StudentEmail,
                Amount: order.TotalAfterCoupon,
                OrderStatus: order.Status,
                PaymentStatus: payment?.Status ?? PaymentStatus.PendingVerification,
                ReceiptImageUrl: payment?.ReceiptImageUrl,
                SenderDetails: payment?.SenderDetails,
                CreatedAt: order.CreatedAt,
                Items: order.Items.Select(i => new OrderItemDto(
                    i.Id, i.CourseId, i.CourseTitle, i.CourseSlug, i.InstructorName, i.UnitPrice
                )).ToList()
            ));
        }

        return list;
    }
}

public record GetPaymentInstructionsQuery : IRequest<InstaPaySettingsDto>;

public class GetPaymentInstructionsQueryHandler(IOptions<InstaPaySettings> options)
    : IRequestHandler<GetPaymentInstructionsQuery, InstaPaySettingsDto>
{
    private readonly InstaPaySettings _settings = options.Value;

    public Task<InstaPaySettingsDto> Handle(GetPaymentInstructionsQuery request, CancellationToken cancellationToken)
    {
        var dto = new InstaPaySettingsDto(
            _settings.AccountHandle,
            _settings.PhoneNumber,
            _settings.PaymentLink,
            _settings.AccountName,
            _settings.Instructions
        );

        return Task.FromResult(dto);
    }
}

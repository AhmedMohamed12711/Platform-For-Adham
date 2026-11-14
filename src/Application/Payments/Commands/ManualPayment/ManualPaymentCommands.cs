using Application.Common.Interfaces;
using Application.Common.Security;
using Application.Payments.DTOs;
using Application.Payments.Models;
using Domain.Identity;
using Domain.Learning;
using Domain.Payments;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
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
    ICurrentUserService? currentUser = null,
    UserManager<User>? userManager = null,
    IEmailSender? emailSender = null)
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
        await PaymentEmailNotifications.NotifyAdminsOfSubmittedReceiptAsync(
            userManager, emailSender, order, cancellationToken);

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
    ICatalogDbContext catalogDb,
    IEmailSender? emailSender = null)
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

        if (order.Status != OrderStatus.PendingVerification)
        {
            return new ManualPaymentActionResultDto(false,
                "An order can only be approved after its InstaPay receipt has been submitted.",
                ["Order is not awaiting payment verification."]);
        }

        var payment = order.Payments
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefault(p => p.Status == PaymentStatus.PendingVerification && p.Gateway == PaymentGateway.InstaPay);

        if (payment == null || string.IsNullOrWhiteSpace(payment.ReceiptImageUrl))
        {
            return new ManualPaymentActionResultDto(false,
                "A valid InstaPay receipt is required before approval.",
                ["Receipt is missing."]);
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

        await PaymentEmailNotifications.NotifyStudentOfDecisionAsync(
            emailSender, order, approved: true, reason: null, cancellationToken);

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

public class RejectManualPaymentCommandHandler(
    IPaymentsDbContext paymentsDb,
    IEmailSender? emailSender = null)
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
        await PaymentEmailNotifications.NotifyStudentOfDecisionAsync(
            emailSender, order, approved: false, request.Reason, cancellationToken);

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

internal static class PaymentEmailNotifications
{
    public static async Task NotifyAdminsOfSubmittedReceiptAsync(
        UserManager<User>? userManager,
        IEmailSender? emailSender,
        Order order,
        CancellationToken cancellationToken)
    {
        if (userManager == null || emailSender == null)
            return;

        try
        {
            var admins = await userManager.GetUsersInRoleAsync(Roles.Admin);
            var subject = $"New InstaPay receipt for order {order.Id}";
            var body = $"<p>A student has submitted an InstaPay receipt for review.</p>" +
                       $"<p><strong>Order:</strong> {order.Id}<br/>" +
                       $"<strong>Amount:</strong> {order.TotalAfterCoupon:0.00}<br/>" +
                       $"<strong>Student:</strong> {System.Net.WebUtility.HtmlEncode(order.StudentEmail)}</p>";

            foreach (var email in admins
                         .Select(admin => admin.Email)
                         .Where(email => !string.IsNullOrWhiteSpace(email))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                await emailSender.SendEmailAsync(email!, subject, body, cancellationToken);
            }
        }
        catch
        {
            // Notifications must never prevent a valid receipt from being queued.
        }
    }

    public static async Task NotifyStudentOfDecisionAsync(
        IEmailSender? emailSender,
        Order order,
        bool approved,
        string? reason,
        CancellationToken cancellationToken)
    {
        if (emailSender == null || string.IsNullOrWhiteSpace(order.StudentEmail))
            return;

        try
        {
            var subject = approved
                ? "Your InstaPay payment has been approved"
                : "Your InstaPay payment needs attention";
            var body = approved
                ? $"<p>Your payment for order <strong>{order.Id}</strong> has been approved. Your courses are now available in your account.</p>"
                : $"<p>Your payment receipt for order <strong>{order.Id}</strong> was not approved.</p>" +
                  $"<p><strong>Reason:</strong> {System.Net.WebUtility.HtmlEncode(reason ?? "Please contact support.")}</p>" +
                  "<p>You may submit a new, clear receipt from your order page.</p>";

            await emailSender.SendEmailAsync(order.StudentEmail, subject, body, cancellationToken);
        }
        catch
        {
            // Payment state has already been committed; an email outage must not roll it back.
        }
    }
}

using Application.Common.Interfaces;
using Domain.Learning;
using Domain.Payments;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Application.Payments.Commands.Webhook;

/// <summary>
/// Processes payment gateway webhook callbacks.
/// Idempotent - duplicate webhook calls are safely ignored.
/// </summary>
public record ProcessWebhookCommand(
    PaymentGateway Gateway,
    string Payload,
    string? Signature
) : IRequest<WebhookProcessResult>;

public record WebhookProcessResult(bool Succeeded, string Message);

public class ProcessWebhookCommandValidator : AbstractValidator<ProcessWebhookCommand>
{
    public ProcessWebhookCommandValidator()
    {
        RuleFor(x => x.Payload).NotEmpty();
        RuleFor(x => x.Signature).NotEmpty();
    }
}

public class ProcessWebhookCommandHandler(
    IPaymentsDbContext paymentsDb,
    ILearningDbContext learningDb,
    ICatalogDbContext catalogDb,
    IPaymentGateway paymentGateway)
    : IRequestHandler<ProcessWebhookCommand, WebhookProcessResult>
{
    public async Task<WebhookProcessResult> Handle(ProcessWebhookCommand request, CancellationToken cancellationToken)
    {
        // Verify webhook signature
        var verification = await paymentGateway.VerifyWebhookAsync(
            request.Payload, request.Signature, cancellationToken);

        if (!verification.IsValid)
        {
            return new WebhookProcessResult(false, "Invalid webhook signature.");
        }

        // GatewayEventId deduplication - check before ANY state access
        // This prevents double-enrollment even if the same event is delivered multiple times
        if (!string.IsNullOrWhiteSpace(verification.EventId))
        {
            var alreadyProcessed = await paymentsDb.Payments
                .AnyAsync(p => p.GatewayEventId == verification.EventId, cancellationToken);

            if (alreadyProcessed)
            {
                return new WebhookProcessResult(true, "Duplicate webhook event — already processed (idempotent).");
            }
        }

        // Find the payment record by gateway reference
        var payment = await paymentsDb.Payments
            .FirstOrDefaultAsync(p => p.GatewayRef == verification.GatewayRef, cancellationToken);

        if (payment == null)
        {
            return new WebhookProcessResult(false, $"Payment with gateway ref '{verification.GatewayRef}' not found.");
        }

        // Idempotency: already processed (status-based fallback)
        if (payment.Status == PaymentStatus.Succeeded)
        {
            return new WebhookProcessResult(true, "Payment already processed (idempotent).");
        }

        // Store GatewayEventId to prevent future duplicate processing
        if (!string.IsNullOrWhiteSpace(verification.EventId))
        {
            payment.GatewayEventId = verification.EventId;
        }

        // Load the order
        var order = await paymentsDb.Orders
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == payment.OrderId, cancellationToken);

        if (order == null)
        {
            return new WebhookProcessResult(false, "Order not found.");
        }

        // Store raw webhook payload for audit
        payment.WebhookPayload = verification.RawPayload;
        payment.ProcessedAt = DateTime.UtcNow;

        if (!verification.IsPaid)
        {
            // Payment failed
            payment.Status = PaymentStatus.Failed;
            order.Status = OrderStatus.Failed;

            await paymentsDb.SaveChangesAsync(cancellationToken);

            return new WebhookProcessResult(true, "Payment failed — order marked as failed.");
        }

        // Amount reconciliation: compare gateway amount vs order total
        // SECURITY: Never skip this check even when AmountPaid == 0 (zero-amount events are always suspicious)
        if (verification.AmountPaid != order.TotalAfterCoupon)
        {
            payment.Status = PaymentStatus.Failed;
            order.Status = OrderStatus.Failed;
            await paymentsDb.SaveChangesAsync(cancellationToken);
            return new WebhookProcessResult(false,
                $"Amount mismatch: gateway reported {verification.AmountPaid} but order total is {order.TotalAfterCoupon}. Flagged for review.");
        }

        // --- ATOMIC PAYMENT - ENROLLMENT ---------------------------------------
        // Mark paid + grant enrollments + update catalog counters inside ONE
        // shared transaction. A partial failure can never leave the order paid
        // without enrollments, or enrollments granted without a paid order.
        payment.Status = PaymentStatus.Succeeded;
        order.Status = OrderStatus.Paid;
        order.PaidAt = DateTime.UtcNow;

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

        var courseIds = order.Items.Select(i => i.CourseId).ToList();
        var courses = await catalogDb.Courses
            .Where(c => courseIds.Contains(c.Id))
            .ToListAsync(cancellationToken);

        foreach (var course in courses)
            course.EnrolledStudentsCount++;

        // Clear student cart upon successful payment
        var cart = await paymentsDb.Carts
            .Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.StudentId == order.StudentId, cancellationToken);
        if (cart != null && cart.Items.Any())
        {
            paymentsDb.CartItems.RemoveRange(cart.Items);
            cart.CouponId = null;
            cart.UpdatedAt = DateTime.UtcNow;
        }

        // Share one database transaction across all three contexts
        // (same SQL Server database -> enlist every context in one commit).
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
            // Fallback (in-memory tests / already inside an ambient transaction):
            // keep the original sequential behavior.
            await paymentsDb.SaveChangesAsync(cancellationToken);
            await learningDb.SaveChangesAsync(cancellationToken);
            await catalogDb.SaveChangesAsync(cancellationToken);
        }

        return new WebhookProcessResult(true, $"Payment confirmed. {order.Items.Count} enrollment(s) granted.");
    }
}

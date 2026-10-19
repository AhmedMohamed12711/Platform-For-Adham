using Application.Common.Interfaces;
using Domain.Payments;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Commands.Refund;

/// <summary>Admin refund an order → marks as Refunded, revokes enrollments.</summary>
public record RefundOrderCommand(Guid OrderId, string Reason) : IRequest<RefundOrderResult>;

public record RefundOrderResult(bool Succeeded, string Message, IReadOnlyList<string> Errors)
{
    public static RefundOrderResult Success(string msg) => new(true, msg, []);
    public static RefundOrderResult Failure(string err) => new(false, string.Empty, [err]);
}

public class RefundOrderCommandValidator : AbstractValidator<RefundOrderCommand>
{
    public RefundOrderCommandValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000);
    }
}

public class RefundOrderCommandHandler(
    IPaymentsDbContext paymentsDb,
    ILearningDbContext learningDb,
    IPaymentGateway paymentGateway)
    : IRequestHandler<RefundOrderCommand, RefundOrderResult>
{
    public async Task<RefundOrderResult> Handle(RefundOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await paymentsDb.Orders
            .Include(o => o.Items)
            .Include(o => o.Payments)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order == null)
            return RefundOrderResult.Failure("Order not found.");

        if (order.Status != OrderStatus.Paid)
            return RefundOrderResult.Failure($"Cannot refund an order with status '{order.Status}'.");

        // Find the successful payment
        var payment = order.Payments.FirstOrDefault(p => p.Status == PaymentStatus.Succeeded);
        if (payment != null && !string.IsNullOrEmpty(payment.GatewayRef))
        {
            // Attempt refund via gateway
            var refundResult = await paymentGateway.RefundAsync(
                payment.GatewayRef, order.TotalAfterCoupon, cancellationToken);

            if (!refundResult.Succeeded)
                return RefundOrderResult.Failure($"Gateway refund failed: {refundResult.Error}");

            payment.Status = PaymentStatus.Refunded;
            payment.ProcessedAt = DateTime.UtcNow;
        }

        // Mark order as refunded
        order.Status = OrderStatus.Refunded;

        // Revoke enrollments
        var courseIds = order.Items.Select(i => i.CourseId).ToList();
        var enrollments = await learningDb.Enrollments
            .Where(e => e.StudentId == order.StudentId && courseIds.Contains(e.CourseId))
            .ToListAsync(cancellationToken);

        foreach (var enrollment in enrollments)
        {
            enrollment.IsRevoked = true;
        }

        await paymentsDb.SaveChangesAsync(cancellationToken);
        await learningDb.SaveChangesAsync(cancellationToken);

        return RefundOrderResult.Success($"Order refunded. {enrollments.Count} enrollment(s) revoked. Reason: {request.Reason}");
    }
}

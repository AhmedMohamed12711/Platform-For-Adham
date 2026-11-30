using Application.Common.Interfaces;
using Application.Payments.Commands.PayPal;
using Domain.Payments;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.BackgroundJobs;

/// <summary>
/// Reconciliation job that finds Pending PayPal orders older than the configured threshold
/// and attempts to capture them. Runs periodically via Hangfire.
/// Handles cases where the PayPal approval callback was missed or the user closed the browser.
/// </summary>
public class OrderReconciliationJob(
    IPaymentsDbContext paymentsDb,
    IMediator mediator,
    ILogger<OrderReconciliationJob> logger)
{
    /// <summary>
    /// How long (minutes) a Pending PayPal order must be open before we try to reconcile it.
    /// Orders created less than this many minutes ago are still awaiting user approval — skip them.
    /// </summary>
    private const int ReconcileAfterMinutes = 15;

    public async Task ReconcilePendingPayPalOrdersAsync()
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-ReconcileAfterMinutes);

        // Find Pending orders that have a PayPal payment with a GatewayRef (PayPalOrderId) set
        // but no capture yet — i.e. user approved in PayPal but we never received the callback.
        var stalePayments = await paymentsDb.Payments
            .Include(p => p.Order)
            .Where(p =>
                p.Gateway == PaymentGateway.PayPal &&
                p.Status == PaymentStatus.Pending &&
                p.GatewayRef != null &&
                p.Order != null &&
                p.Order.Status == OrderStatus.Pending &&
                p.Order.CreatedAt <= cutoff)
            .AsNoTracking()
            .ToListAsync();

        if (stalePayments.Count == 0)
        {
            logger.LogDebug("OrderReconciliationJob: no stale PayPal payments found.");
            return;
        }

        logger.LogInformation(
            "OrderReconciliationJob: found {Count} stale PayPal payment(s) to reconcile.",
            stalePayments.Count);

        foreach (var payment in stalePayments)
        {
            try
            {
                var result = await mediator.Send(
                    new CapturePayPalOrderCommand(payment.GatewayRef!, payment.OrderId));

                if (result.Succeeded)
                {
                    logger.LogInformation(
                        "OrderReconciliationJob: captured PayPal order {PayPalRef} for internal order {OrderId}.",
                        payment.GatewayRef,
                        payment.OrderId);
                }
                else
                {
                    logger.LogWarning(
                        "OrderReconciliationJob: capture attempt for PayPal order {PayPalRef} returned failure: {Errors}.",
                        payment.GatewayRef,
                        string.Join("; ", result.Errors));
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "OrderReconciliationJob: unhandled exception while reconciling PayPal order {PayPalRef}.",
                    payment.GatewayRef);
            }
        }
    }
}


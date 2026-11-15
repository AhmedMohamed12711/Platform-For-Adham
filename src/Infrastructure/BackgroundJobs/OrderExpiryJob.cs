using Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Application.Common.Interfaces;

namespace Infrastructure.BackgroundJobs;

/// <summary>
/// Cancels Pending orders that have been open longer than 30 minutes.
/// Also decrements Coupon.UsedCount when a coupon was applied to the cancelled order.
/// Separated from CertificateIssuingJob — a certificate job must not expire orders.
/// </summary>
public class OrderExpiryJob(
    IPaymentsDbContext paymentsDb,
    ILogger<OrderExpiryJob> logger)
{
    public async Task CancelExpiredPendingOrdersAsync()
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-30);
        var orders = await paymentsDb.Orders
            .Include(o => o.Payments)
            .Where(o => o.Status == OrderStatus.Pending && o.CreatedAt <= cutoff)
            .ToListAsync();

        if (orders.Count == 0)
        {
            return;
        }

        // Collect coupon IDs that need to be decremented
        var couponIds = orders
            .Where(o => o.CouponId.HasValue)
            .Select(o => o.CouponId!.Value)
            .Distinct()
            .ToList();

        foreach (var order in orders)
        {
            order.Status = OrderStatus.Cancelled;
            foreach (var payment in order.Payments.Where(p => p.Status == PaymentStatus.Pending))
            {
                payment.Status = PaymentStatus.Cancelled;
                payment.ProcessedAt = DateTime.UtcNow;
            }
        }

        // Decrement coupon UsedCount for each cancelled order that had a coupon
        if (couponIds.Count > 0)
        {
            var coupons = await paymentsDb.Coupons
                .Where(c => couponIds.Contains(c.Id))
                .ToListAsync();

            // Count how many orders used each coupon
            var couponUsageCounts = orders
                .Where(o => o.CouponId.HasValue)
                .GroupBy(o => o.CouponId!.Value)
                .ToDictionary(g => g.Key, g => g.Count());

            foreach (var coupon in coupons)
            {
                if (couponUsageCounts.TryGetValue(coupon.Id, out var count))
                {
                    coupon.UsedCount = Math.Max(0, coupon.UsedCount - count);
                }
            }
        }

        await paymentsDb.SaveChangesAsync();
        logger.LogInformation(
            "Cancelled {OrderCount} expired pending order(s). Decremented coupon usage for {CouponCount} coupon(s).",
            orders.Count,
            couponIds.Count);
    }
}

using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Services;

internal static class PaymentConcurrencyHelper
{
    public static bool IsGatewayEventIdUniqueViolation(DbUpdateException ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;
        return message.Contains("GatewayEventId", StringComparison.OrdinalIgnoreCase)
               || message.Contains("IX_Payments_GatewayEventId", StringComparison.OrdinalIgnoreCase);
    }
}


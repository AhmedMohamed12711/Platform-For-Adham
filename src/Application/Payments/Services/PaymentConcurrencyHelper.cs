using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Services;

internal static class PaymentConcurrencyHelper
{
    public static bool IsGatewayEventIdUniqueViolation(DbUpdateException ex)
    {
        var inner = ex.InnerException;
        var message = inner?.Message ?? ex.Message;
        var mentionsIndex = message.Contains("GatewayEventId", StringComparison.OrdinalIgnoreCase)
            || message.Contains("IX_Payments_GatewayEventId", StringComparison.OrdinalIgnoreCase);

        if (!mentionsIndex)
            return false;

        // For SQL Server (Microsoft.Data.SqlClient.SqlException), verify error 2601 or 2627.
        if (inner?.GetType().GetProperty("Number")?.GetValue(inner) is int sqlErrorNumber)
        {
            return sqlErrorNumber is 2601 or 2627;
        }

        return true;
    }
}

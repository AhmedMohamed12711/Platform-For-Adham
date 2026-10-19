using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Api.Health;

public class DatabaseHealthCheck(
    IdentityDbContext identityDb,
    CatalogDbContext catalogDb,
    PaymentsDbContext paymentsDb,
    LearningDbContext learningDb) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var checks = await Task.WhenAll(
            identityDb.Database.CanConnectAsync(cancellationToken),
            catalogDb.Database.CanConnectAsync(cancellationToken),
            paymentsDb.Database.CanConnectAsync(cancellationToken),
            learningDb.Database.CanConnectAsync(cancellationToken));

        return checks.All(x => x)
            ? HealthCheckResult.Healthy("All database contexts can connect.")
            : HealthCheckResult.Unhealthy("One or more database contexts cannot connect.");
    }
}

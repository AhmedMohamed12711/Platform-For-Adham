using Application.Common.Interfaces;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Api.Health;

/// <summary>
/// Readiness check — verifies storage directory is writable.
/// Used by load balancers to determine whether to send traffic to this instance.
/// </summary>
public class StorageHealthCheck(IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var basePath = configuration["FileStorage:BasePath"]
                ?? Path.Combine(AppContext.BaseDirectory, "App_Data", "storage");

            Directory.CreateDirectory(basePath);

            var testFile = Path.Combine(basePath, $".healthcheck-{Guid.NewGuid():N}");
            await File.WriteAllTextAsync(testFile, "ok", cancellationToken);
            File.Delete(testFile);

            return HealthCheckResult.Healthy("Storage directory is writable.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Storage directory is not writable.", ex);
        }
    }
}


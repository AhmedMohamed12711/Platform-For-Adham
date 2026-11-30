using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Testcontainers.MsSql;

namespace Tests.Integration;

[Collection("SqlServer")]
public class MigrationIntegrationTests(SqlServerFixture fixture)
{
    [Fact]
    public async Task ApplyMigrationsAsync_EmptySqlServer_CreatesAllSchemasAndIsIdempotent()
    {
        // Use a dedicated fresh database inside the shared SQL Server container
        var dbName = $"migtest_{Guid.NewGuid():N}";
        var baseConn = fixture.ConnectionString;
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(baseConn)
        {
            InitialCatalog = dbName
        };
        var connStr = builder.ConnectionString;

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddConsole().SetMinimumLevel(LogLevel.Warning));
        services.AddDbContext<IdentityDbContext>(o => o.UseSqlServer(connStr,
            b => b.MigrationsAssembly(typeof(IdentityDbContext).Assembly.FullName)));
        services.AddDbContext<CatalogDbContext>(o => o.UseSqlServer(connStr,
            b => b.MigrationsAssembly(typeof(CatalogDbContext).Assembly.FullName)));
        services.AddDbContext<PaymentsDbContext>(o => o.UseSqlServer(connStr,
            b => b.MigrationsAssembly(typeof(PaymentsDbContext).Assembly.FullName)));
        services.AddDbContext<LearningDbContext>(o => o.UseSqlServer(connStr,
            b => b.MigrationsAssembly(typeof(LearningDbContext).Assembly.FullName)));

        using var sp = services.BuildServiceProvider();

        // First run: creates DB and applies all 4 context migrations
        await Infrastructure.DependencyInjection.ApplyMigrationsAsync(sp);

        // Second run: must succeed idempotently with zero pending migrations
        await Infrastructure.DependencyInjection.ApplyMigrationsAsync(sp);

        using var scope = sp.CreateScope();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        var pending = await paymentsDb.Database.GetPendingMigrationsAsync();
        Assert.Empty(pending);

        // Verify AddPaymentsPerformanceIndexes & AddUploadQuotaUsage indexes exist on SQL Server
        var indexCount = await paymentsDb.Database
            .SqlQueryRaw<int>(
                """
                SELECT COUNT(*) AS [Value]
                FROM sys.indexes
                WHERE name IN (
                    'IX_Orders_Status_CreatedAt',
                    'IX_Payments_GatewayRef_Gateway',
                    'IX_Payments_GatewayEventId',
                    'IX_UploadQuotaUsages_UserId_DayUtc'
                )
                """)
            .SingleAsync();

        Assert.Equal(4, indexCount);
    }
}

using Application.Common.Interfaces;
using Domain.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Storage;

/// <summary>
/// Persists daily upload byte usage in SQL Server using an atomic conditional UPDATE
/// so quotas survive restarts/deploys and concurrent uploads cannot exceed the limit.
/// </summary>
public class SqlUploadQuotaService(ICatalogDbContext db) : IUploadQuotaService
{
    private static readonly SemaphoreSlim InMemoryLock = new(1, 1);

    public async Task<string?> CheckRemainingAsync(
        Guid userId,
        long bytes,
        long dailyLimitBytes,
        CancellationToken ct = default)
    {
        if (dailyLimitBytes <= 0)
            return null;

        if (bytes > dailyLimitBytes)
            return QuotaExceededMessage(dailyLimitBytes);

        var dayUtc = DateTime.UtcNow.Date;
        var used = await db.UploadQuotaUsages
            .AsNoTracking()
            .Where(x => x.UserId == userId && x.DayUtc == dayUtc)
            .Select(x => (long?)x.BytesUsed)
            .FirstOrDefaultAsync(ct) ?? 0L;

        return used + bytes > dailyLimitBytes
            ? QuotaExceededMessage(dailyLimitBytes)
            : null;
    }

    public async Task<string?> TryConsumeAsync(
        Guid userId,
        long bytes,
        long dailyLimitBytes,
        CancellationToken ct = default)
    {
        if (dailyLimitBytes <= 0)
            return null;

        if (bytes > dailyLimitBytes)
            return QuotaExceededMessage(dailyLimitBytes);

        var dayUtc = DateTime.UtcNow.Date;

        if (!db.Database.IsRelational())
        {
            await InMemoryLock.WaitAsync(ct);
            try
            {
                var row = await db.UploadQuotaUsages
                    .FirstOrDefaultAsync(x => x.UserId == userId && x.DayUtc == dayUtc, ct);

                var current = row?.BytesUsed ?? 0L;
                if (current + bytes > dailyLimitBytes)
                    return QuotaExceededMessage(dailyLimitBytes);

                if (row is null)
                {
                    db.UploadQuotaUsages.Add(new UploadQuotaUsage
                    {
                        UserId = userId,
                        DayUtc = dayUtc,
                        BytesUsed = bytes
                    });
                }
                else
                {
                    row.BytesUsed += bytes;
                }

                await db.SaveChangesAsync(ct);
                return null;
            }
            finally
            {
                InMemoryLock.Release();
            }
        }

        var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE [UploadQuotaUsages]
            SET [BytesUsed] = [BytesUsed] + {bytes}
            WHERE [UserId] = {userId} AND [DayUtc] = {dayUtc} AND [BytesUsed] + {bytes} <= {dailyLimitBytes}
            """, ct);

        if (affected == 1)
            return null;

        var exists = await db.UploadQuotaUsages
            .AsNoTracking()
            .AnyAsync(x => x.UserId == userId && x.DayUtc == dayUtc, ct);

        if (exists)
            return QuotaExceededMessage(dailyLimitBytes);

        db.UploadQuotaUsages.Add(new UploadQuotaUsage
        {
            UserId = userId,
            DayUtc = dayUtc,
            BytesUsed = bytes
        });

        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException)
        {
            // Another concurrent request inserted the row first; retry the atomic UPDATE once.
            if (db is DbContext efDb)
                efDb.ChangeTracker.Clear();

            var retryAffected = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE [UploadQuotaUsages]
                SET [BytesUsed] = [BytesUsed] + {bytes}
                WHERE [UserId] = {userId} AND [DayUtc] = {dayUtc} AND [BytesUsed] + {bytes} <= {dailyLimitBytes}
                """, ct);

            return retryAffected == 1 ? null : QuotaExceededMessage(dailyLimitBytes);
        }
    }

    private static string QuotaExceededMessage(long dailyLimitBytes) =>
        $"Daily upload quota ({dailyLimitBytes / (1024 * 1024)} MB) exceeded.";
}


namespace Application.Common.Interfaces;

public interface IUploadQuotaService
{
    /// <summary>
    /// Fast pre-check before reading/scanning a large upload. Does not consume quota.
    /// Returns an error message if the daily quota would be exceeded; otherwise null.
    /// </summary>
    Task<string?> CheckRemainingAsync(Guid userId, long bytes, long dailyLimitBytes, CancellationToken ct = default);

    /// <summary>
    /// Atomically consumes <paramref name="bytes"/> from the user's daily quota.
    /// Returns an error message if the daily quota would be exceeded; otherwise null.
    /// </summary>
    Task<string?> TryConsumeAsync(Guid userId, long bytes, long dailyLimitBytes, CancellationToken ct = default);
}


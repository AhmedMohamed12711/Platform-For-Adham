namespace Domain.Catalog;

/// <summary>
/// Tracks persistent daily upload bytes per user (UTC day) so quotas survive app restarts and deploys.
/// </summary>
public class UploadQuotaUsage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public DateTime DayUtc { get; set; }
    public long BytesUsed { get; set; }
}


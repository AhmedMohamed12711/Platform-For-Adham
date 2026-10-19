namespace Domain.Learning;

/// <summary>
/// A secure, time-limited download token for a lesson asset.
/// Stored by hash only, so the raw token is only shown once to the client.
/// </summary>
public class DownloadToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid Token { get; set; } = Guid.NewGuid();
    public string TokenHash { get; set; } = string.Empty;
    public Guid StudentId { get; set; }
    public Guid UserId { get => StudentId; set => StudentId = value; }
    public Guid LessonId { get; set; }
    public string StorageKey { get; set; } = string.Empty;
    public string ResourceKey { get => StorageKey; set => StorageKey = value; }
    public string FileName { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public bool IsExpired => DateTime.UtcNow > ExpiresAt;
}

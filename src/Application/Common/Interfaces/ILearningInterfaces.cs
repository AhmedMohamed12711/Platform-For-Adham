using Domain.Learning;
using Microsoft.EntityFrameworkCore;

namespace Application.Common.Interfaces;

/// <summary>Extends ILearningDbContext with LessonProgress tracking.</summary>
public interface ILearningProgressDbContext
{
    DbSet<LessonProgress> LessonProgressRecords { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Abstraction over file storage (S3 / R2 / local).</summary>
public interface IFileStorage
{
    /// <summary>Generate a signed, time-limited URL to stream or download a file.</summary>
    Task<string> GetSignedUrlAsync(string storageKey, TimeSpan expiry, CancellationToken ct = default);

    /// <summary>List all keys under a given prefix.</summary>
    Task<IReadOnlyList<string>> ListKeysAsync(string prefix, CancellationToken ct = default);
}

/// <summary>Persistent, single-use storage for download tokens.</summary>
public interface IDownloadTokenCache
{
    Task StoreAsync(DownloadToken token, CancellationToken cancellationToken = default);
    Task<DownloadToken?> ConsumeAsync(Guid tokenId, CancellationToken cancellationToken = default);
}

/// <summary>Queues background work without tying Application handlers to a concrete job runner.</summary>
public interface IBackgroundJobScheduler
{
    void EnqueueCertificateIssuing(Guid studentId, Guid courseId, string studentName);
}

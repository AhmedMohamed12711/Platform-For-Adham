using System.Security.Cryptography;
using System.Text;
using Application.Common.Interfaces;
using Domain.Learning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Storage;

/// <summary>
/// Mock storage for Development only. Returns fake CDN URLs.
/// Never register this in Production.
/// </summary>
public class MockFileStorage : IFileStorage
{
    public Task<string> GetSignedUrlAsync(string storageKey, TimeSpan expiry, CancellationToken ct = default)
    {
        var timestamp = DateTimeOffset.UtcNow.Add(expiry).ToUnixTimeSeconds();
        var signedUrl = $"https://cdn.3dplatform.com/assets/{storageKey}?expires={timestamp}&signature=mock_sig_{Guid.NewGuid():N}";
        return Task.FromResult(signedUrl);
    }

    public Task<IReadOnlyList<string>> ListKeysAsync(string prefix, CancellationToken ct = default)
    {
        IReadOnlyList<string> keys = new List<string>
        {
            $"{prefix}/lesson_video_hd.mp4",
            $"{prefix}/resources_3d_assets.zip",
            $"{prefix}/textures_pack.rar"
        };
        return Task.FromResult(keys);
    }
}

/// <summary>
/// Local disk file storage for Production on shared hosting (MonsterASP).
/// Stores files in App_Data/storage — outside wwwroot, not publicly accessible.
/// Returns a URL pointing to the authenticated download endpoint.
/// </summary>
public class LocalDiskFileStorage(IConfiguration configuration, ILogger<LocalDiskFileStorage> logger) : IFileStorage
{
    private readonly string _basePath = configuration["FileStorage:BasePath"]
        ?? Path.Combine(AppContext.BaseDirectory, "App_Data", "storage");

    private readonly string _baseUrl = configuration["FileStorage:BaseUrl"]
        ?? "https://platformofcourses.runasp.net";

    public Task<string> GetSignedUrlAsync(string storageKey, TimeSpan expiry, CancellationToken ct = default)
    {
        // For local disk: return a URL to our authenticated download endpoint
        // The token system (DbDownloadTokenCache) handles single-use / expiry
        var url = $"{_baseUrl.TrimEnd('/')}/api/progress/files/{Uri.EscapeDataString(storageKey)}";
        logger.LogDebug("Generated download URL for key {StorageKey}", storageKey);
        return Task.FromResult(url);
    }

    public Task<IReadOnlyList<string>> ListKeysAsync(string prefix, CancellationToken ct = default)
    {
        var dir = Path.Combine(_basePath, prefix.Replace('/', Path.DirectorySeparatorChar));
        IReadOnlyList<string> keys = Directory.Exists(dir)
            ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => f.Replace(_basePath, "").TrimStart(Path.DirectorySeparatorChar).Replace('\\', '/'))
                .ToList()
            : new List<string>();
        return Task.FromResult(keys);
    }
}

public class DbDownloadTokenCache(ILearningDbContext dbContext) : IDownloadTokenCache
{
    public async Task StoreAsync(DownloadToken token, CancellationToken cancellationToken = default)
    {
        token.TokenHash = HashToken(token.Token);
        dbContext.DownloadTokens.Add(token);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<DownloadToken?> ConsumeAsync(Guid tokenId, CancellationToken cancellationToken = default)
    {
        var tokenHash = HashToken(tokenId);
        var token = await dbContext.DownloadTokens
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

        if (token == null)
        {
            return null;
        }

        dbContext.DownloadTokens.Remove(token);
        await dbContext.SaveChangesAsync(cancellationToken);

        return token.IsExpired ? null : token;
    }

    private static string HashToken(Guid token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token.ToString("N")));
        return Convert.ToHexString(bytes);
    }
}

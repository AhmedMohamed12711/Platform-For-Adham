using System.Security.Cryptography;
using System.Text;
using Application.Common.Interfaces;
using Domain.Learning;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Storage;

public class MockFileStorage : IFileStorage
{
    public Task<string> GetSignedUrlAsync(string storageKey, TimeSpan expiry, CancellationToken ct = default)
    {
        // Mock signed URL format with expiry timestamp and signature token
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

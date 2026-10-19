using System.Security.Cryptography;

namespace Domain.Identity;

/// <summary>
/// Rotating refresh token entity. Stored hashed in the database.
/// When a refresh token is used, it is revoked and a new one is issued.
/// </summary>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }

    /// <summary>SHA-256 hash of the actual token value (we never store the raw token).</summary>
    public string TokenHash { get; set; } = string.Empty;

    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? RevokedAt { get; set; }

    /// <summary>If this token was replaced by a new one, reference to the replacement.</summary>
    public Guid? ReplacedByTokenId { get; set; }

    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
    public bool IsRevoked => RevokedAt != null;
    public bool IsActive => !IsExpired && !IsRevoked;

    /// <summary>Generate a cryptographically secure random token string.</summary>
    public static string GenerateTokenValue()
    {
        var randomBytes = new byte[64];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(randomBytes);
        return Convert.ToBase64String(randomBytes);
    }

    /// <summary>Hash the raw token value using SHA-256 for secure storage.</summary>
    public static string HashToken(string tokenValue)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(tokenValue);
        var hash = SHA256.HashData(bytes);
        return Convert.ToBase64String(hash);
    }
}

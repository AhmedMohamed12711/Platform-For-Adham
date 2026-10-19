namespace Application.Common.Interfaces;

/// <summary>
/// Abstraction for issuing and validating JWT access tokens.
/// Implemented in Infrastructure.
/// </summary>
public interface ITokenService
{
    string CreateAccessToken(Guid userId, string email, IEnumerable<string> roles);

    string GenerateRefreshToken();

    /// <summary>Returns the SHA-256 hash (Base64) used to store refresh tokens at rest.</summary>
    string HashToken(string token);
}

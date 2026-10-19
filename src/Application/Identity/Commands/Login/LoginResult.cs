using Application.Identity.DTOs;

namespace Application.Identity.Commands.Login;

public record LoginResult(
    bool Succeeded,
    string? AccessToken,
    DateTime? ExpiresAt,
    string? RefreshToken,
    DateTime? RefreshTokenExpiresAt,
    UserDto? User,
    IReadOnlyList<string> Errors)
{
    public static LoginResult Success(string token, DateTime expiresAt, string refreshToken, DateTime refreshTokenExpiresAt, UserDto user) =>
        new(true, token, expiresAt, refreshToken, refreshTokenExpiresAt, user, []);

    public static LoginResult Failure(string error) =>
        new(false, null, null, null, null, null, [error]);

    public static LoginResult Failure(IEnumerable<string> errors) =>
        new(false, null, null, null, null, null, errors.ToList());
}


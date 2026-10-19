using Application.Common.Interfaces;
using Application.Identity.DTOs;
using Domain.Identity;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Application.Identity.Commands.RefreshToken;

// ─── Refresh Token ────────────────────────────────────────────────────────────

public record RefreshTokenCommand(string RefreshToken) : IRequest<RefreshTokenResult>;

public record RefreshTokenResult(
    bool Succeeded,
    string? AccessToken,
    DateTime? ExpiresAt,
    string? RefreshToken,
    DateTime? RefreshTokenExpiresAt,
    UserDto? User,
    IReadOnlyList<string> Errors)
{
    public static RefreshTokenResult Success(string token, DateTime expiresAt, string refreshToken, DateTime refreshTokenExpiresAt, UserDto user) =>
        new(true, token, expiresAt, refreshToken, refreshTokenExpiresAt, user, []);

    public static RefreshTokenResult Failure(string error) =>
        new(false, null, null, null, null, null, [error]);
}

public class RefreshTokenCommandValidator : AbstractValidator<RefreshTokenCommand>
{
    public RefreshTokenCommandValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty().WithMessage("Refresh token is required.");
    }
}

public class RefreshTokenCommandHandler(
    UserManager<User> userManager,
    IJwtTokenGenerator tokenGenerator,
    IIdentityDbContext identityDb,
    IAuthSettings authSettings)
    : IRequestHandler<RefreshTokenCommand, RefreshTokenResult>
{
    public async Task<RefreshTokenResult> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        var tokenHash = Domain.Identity.RefreshToken.HashToken(request.RefreshToken);

        // Find the stored refresh token by its hash
        var storedToken = await identityDb.RefreshTokens
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

        if (storedToken == null)
        {
            return RefreshTokenResult.Failure("Invalid refresh token.");
        }

        if (!storedToken.IsActive)
        {
            // If someone tries to reuse a revoked token, revoke ALL tokens for this user (stolen token detection)
            if (storedToken.IsRevoked)
            {
                var allUserTokens = await identityDb.RefreshTokens
                    .Where(t => t.UserId == storedToken.UserId && t.RevokedAt == null)
                    .ToListAsync(cancellationToken);

                foreach (var t in allUserTokens)
                {
                    t.RevokedAt = DateTime.UtcNow;
                }

                await identityDb.SaveChangesAsync(cancellationToken);
            }

            return RefreshTokenResult.Failure("Refresh token is expired or revoked.");
        }

        // Find the user
        var user = await userManager.FindByIdAsync(storedToken.UserId.ToString());
        if (user == null)
        {
            return RefreshTokenResult.Failure("User not found.");
        }

        var roles = await userManager.GetRolesAsync(user);

        // Revoke old token (rotation)
        storedToken.RevokedAt = DateTime.UtcNow;

        // Generate new refresh token
        var newRefreshTokenValue = Domain.Identity.RefreshToken.GenerateTokenValue();
        var newRefreshTokenExpiry = DateTime.UtcNow.AddDays(authSettings.RefreshTokenExpiryInDays);
        var newRefreshToken = new Domain.Identity.RefreshToken
        {
            UserId = user.Id,
            TokenHash = Domain.Identity.RefreshToken.HashToken(newRefreshTokenValue),
            ExpiresAt = newRefreshTokenExpiry,
            CreatedAt = DateTime.UtcNow
        };

        storedToken.ReplacedByTokenId = newRefreshToken.Id;
        identityDb.RefreshTokens.Add(newRefreshToken);

        // Generate new access token
        var (accessToken, accessTokenExpiresAt) = tokenGenerator.GenerateToken(user, roles);

        await identityDb.SaveChangesAsync(cancellationToken);

        var userDto = new UserDto(
            user.Id,
            user.Email ?? string.Empty,
            user.FullName,
            roles.ToList(),
            user.AvatarUrl,
            user.Bio
        );

        return RefreshTokenResult.Success(accessToken, accessTokenExpiresAt, newRefreshTokenValue, newRefreshTokenExpiry, userDto);
    }
}

// ─── Revoke Token ─────────────────────────────────────────────────────────────

public record RevokeTokenCommand(string RefreshToken) : IRequest<bool>;

public class RevokeTokenCommandHandler(IIdentityDbContext identityDb)
    : IRequestHandler<RevokeTokenCommand, bool>
{
    public async Task<bool> Handle(RevokeTokenCommand request, CancellationToken cancellationToken)
    {
        var tokenHash = Domain.Identity.RefreshToken.HashToken(request.RefreshToken);

        var storedToken = await identityDb.RefreshTokens
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

        if (storedToken == null || !storedToken.IsActive)
        {
            return false;
        }

        storedToken.RevokedAt = DateTime.UtcNow;
        await identityDb.SaveChangesAsync(cancellationToken);
        return true;
    }
}

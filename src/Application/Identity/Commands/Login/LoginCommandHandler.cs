using Application.Common.Interfaces;
using Application.Identity.DTOs;
using Domain.Identity;
using MediatR;
using Microsoft.AspNetCore.Identity;

namespace Application.Identity.Commands.Login;

public class LoginCommandHandler(
    UserManager<User> userManager,
    IJwtTokenGenerator tokenGenerator,
    IIdentityDbContext identityDb,
    IAuthSettings authSettings)
    : IRequestHandler<LoginCommand, LoginResult>
{
    public async Task<LoginResult> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByEmailAsync(request.Email);
        if (user == null)
        {
            return LoginResult.Failure("Invalid email or password.");
        }

        var isPasswordValid = await userManager.CheckPasswordAsync(user, request.Password);
        if (!isPasswordValid)
        {
            return LoginResult.Failure("Invalid email or password.");
        }

        var roles = await userManager.GetRolesAsync(user);
        var (token, expiresAt) = tokenGenerator.GenerateToken(user, roles);

        // Generate rotating refresh token
        var refreshTokenValue = Domain.Identity.RefreshToken.GenerateTokenValue();
        var refreshTokenExpiry = DateTime.UtcNow.AddDays(authSettings.RefreshTokenExpiryInDays);
        var refreshTokenEntity = new Domain.Identity.RefreshToken
        {
            UserId = user.Id,
            TokenHash = Domain.Identity.RefreshToken.HashToken(refreshTokenValue),
            ExpiresAt = refreshTokenExpiry,
            CreatedAt = DateTime.UtcNow
        };

        identityDb.RefreshTokens.Add(refreshTokenEntity);
        await identityDb.SaveChangesAsync(cancellationToken);

        var userDto = new UserDto(
            user.Id,
            user.Email ?? string.Empty,
            user.FullName,
            roles.ToList(),
            user.AvatarUrl,
            user.Bio
        );

        return LoginResult.Success(token, expiresAt, refreshTokenValue, refreshTokenExpiry, userDto);
    }
}

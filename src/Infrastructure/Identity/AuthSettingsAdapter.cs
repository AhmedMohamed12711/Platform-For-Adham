using Application.Common.Interfaces;
using Microsoft.Extensions.Options;

namespace Infrastructure.Identity;

/// <summary>
/// Adapts JwtSettings (Infrastructure config) to IAuthSettings (Application interface).
/// This preserves Clean Architecture — Application never references Infrastructure directly.
/// </summary>
public class AuthSettingsAdapter(IOptions<JwtSettings> jwtOptions) : IAuthSettings
{
    public int RefreshTokenExpiryInDays => jwtOptions.Value.RefreshTokenExpiryInDays;
}

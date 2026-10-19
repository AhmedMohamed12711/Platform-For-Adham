namespace Application.Common.Interfaces;

/// <summary>
/// Authentication configuration abstraction. 
/// Defined in Application to avoid referencing Infrastructure.
/// Implemented by binding from appsettings in Infrastructure.
/// </summary>
public interface IAuthSettings
{
    int RefreshTokenExpiryInDays { get; }
}

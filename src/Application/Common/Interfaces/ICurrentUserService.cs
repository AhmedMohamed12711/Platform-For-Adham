namespace Application.Common.Interfaces;

/// <summary>
/// Abstraction over the authenticated user context (filled from JWT claims).
/// </summary>
public interface ICurrentUserService
{
    Guid? UserId { get; }
    string? Email { get; }
    string? FullName { get; }
    IReadOnlyList<string> Roles { get; }
}

using System.Security.Claims;
using Application.Common.Interfaces;

namespace Api.Services;

/// <summary>
/// Reads the authenticated user context from JWT claims in HttpContext.
/// Registered as Scoped so it's resolved per-request.
/// </summary>
public class CurrentUserService(IHttpContextAccessor httpContextAccessor) : ICurrentUserService
{
    public Guid? UserId
    {
        get
        {
            var sub = httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(sub, out var id) ? id : null;
        }
    }

    public string? Email =>
        httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.Email);

    public string? FullName =>
        httpContextAccessor.HttpContext?.User.FindFirstValue("name");

    public IReadOnlyList<string> Roles =>
        httpContextAccessor.HttpContext?.User.FindAll(ClaimTypes.Role)
            .Select(c => c.Value)
            .ToList()
        ?? [];
}

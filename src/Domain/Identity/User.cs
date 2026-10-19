using Microsoft.AspNetCore.Identity;

namespace Domain.Identity;

/// <summary>
/// Application user extending ASP.NET Core Identity with platform-specific profile fields.
/// </summary>
public class User : IdentityUser<Guid>
{
    public string FullName { get; set; } = string.Empty;

    public string? AvatarUrl { get; set; }

    /// <summary>Used as the instructor public bio. Null for students.</summary>
    public string? Bio { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

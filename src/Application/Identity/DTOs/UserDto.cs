namespace Application.Identity.DTOs;

public record UserDto(
    Guid Id,
    string Email,
    string FullName,
    IReadOnlyList<string> Roles,
    string? AvatarUrl,
    string? Bio
);

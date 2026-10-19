using Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Admin.Queries;

// ─── List Users (Admin) ────────────────────────────────────────────────────────

public record GetUsersQuery(
    string? Search,
    string? Role,
    int Page = 1,
    int PageSize = 20) : IRequest<PagedUsersDto>;

public record PagedUsersDto(
    IReadOnlyList<AdminUserDto> Users,
    int TotalCount,
    int Page,
    int PageSize);

public record AdminUserDto(
    Guid Id,
    string FullName,
    string Email,
    string? AvatarUrl,
    IReadOnlyList<string> Roles,
    DateTimeOffset CreatedAt,
    bool IsActive);

public class GetUsersQueryHandler(
    IIdentityDbContext identityDb,
    Microsoft.AspNetCore.Identity.UserManager<Domain.Identity.User> userManager)
    : IRequestHandler<GetUsersQuery, PagedUsersDto>
{
    public async Task<PagedUsersDto> Handle(GetUsersQuery request, CancellationToken cancellationToken)
    {
        var query = identityDb.Users.AsNoTracking().AsQueryable();

        // Search
        if (!string.IsNullOrEmpty(request.Search))
        {
            var search = request.Search.ToLower();
            query = query.Where(u =>
                u.FullName.ToLower().Contains(search) ||
                u.Email!.ToLower().Contains(search));
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var users = await query
            .OrderByDescending(u => u.CreatedAt)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);

        var userDtos = new List<AdminUserDto>();
        foreach (var user in users)
        {
            var roles = await userManager.GetRolesAsync(user);

            // Filter by role if specified
            if (!string.IsNullOrEmpty(request.Role) &&
                !roles.Contains(request.Role, StringComparer.OrdinalIgnoreCase))
                continue;

            userDtos.Add(new AdminUserDto(
                user.Id, user.FullName, user.Email ?? "",
                user.AvatarUrl, roles.ToList(),
                user.CreatedAt, !user.LockoutEnd.HasValue || user.LockoutEnd <= DateTimeOffset.UtcNow
            ));
        }

        return new PagedUsersDto(userDtos, totalCount, request.Page, request.PageSize);
    }
}

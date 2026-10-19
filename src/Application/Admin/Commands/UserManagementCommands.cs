using MediatR;
using Microsoft.AspNetCore.Identity;

namespace Application.Admin.Commands;

// ─── Update User Roles (Admin) ─────────────────────────────────────────────────

public record UpdateUserRolesCommand(
    Guid UserId,
    IReadOnlyList<string> Roles) : IRequest<UpdateUserRolesResult>;

public record UpdateUserRolesResult(bool Succeeded, string Message, IReadOnlyList<string> Errors)
{
    public static UpdateUserRolesResult Success(string msg) => new(true, msg, []);
    public static UpdateUserRolesResult Failure(params string[] errs) => new(false, "", errs);
}

public class UpdateUserRolesCommandHandler(
    UserManager<Domain.Identity.User> userManager)
    : IRequestHandler<UpdateUserRolesCommand, UpdateUserRolesResult>
{
    private static readonly HashSet<string> AllowedRoles = ["Student", "Instructor", "Admin"];

    public async Task<UpdateUserRolesResult> Handle(UpdateUserRolesCommand request, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(request.UserId.ToString());
        if (user == null)
            return UpdateUserRolesResult.Failure("User not found.");

        // Validate roles
        var invalid = request.Roles.Where(r => !AllowedRoles.Contains(r)).ToList();
        if (invalid.Any())
            return UpdateUserRolesResult.Failure($"Invalid roles: {string.Join(", ", invalid)}");

        // Remove existing roles and add new ones
        var currentRoles = await userManager.GetRolesAsync(user);
        await userManager.RemoveFromRolesAsync(user, currentRoles);
        await userManager.AddToRolesAsync(user, request.Roles);

        return UpdateUserRolesResult.Success($"Roles updated to: {string.Join(", ", request.Roles)}");
    }
}

// ─── Toggle User Lock (Admin) ──────────────────────────────────────────────────

public record ToggleUserLockCommand(Guid UserId, bool Lock) : IRequest<ToggleUserLockResult>;

public record ToggleUserLockResult(bool Succeeded, string Message);

public class ToggleUserLockCommandHandler(
    UserManager<Domain.Identity.User> userManager)
    : IRequestHandler<ToggleUserLockCommand, ToggleUserLockResult>
{
    public async Task<ToggleUserLockResult> Handle(ToggleUserLockCommand request, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(request.UserId.ToString());
        if (user == null)
            return new ToggleUserLockResult(false, "User not found.");

        if (request.Lock)
        {
            // Lock for 100 years = effectively permanent
            await userManager.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddYears(100));
            return new ToggleUserLockResult(true, $"User '{user.FullName}' has been locked.");
        }
        else
        {
            await userManager.SetLockoutEndDateAsync(user, null);
            return new ToggleUserLockResult(true, $"User '{user.FullName}' has been unlocked.");
        }
    }
}

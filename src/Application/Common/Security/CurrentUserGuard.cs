using Application.Common.Interfaces;

namespace Application.Common.Security;

public static class CurrentUserGuard
{
    public static Guid ResolveUserId(
        ICurrentUserService? currentUser,
        Guid requestedUserId,
        string userLabel,
        bool allowAdmin = false)
    {
        var authenticatedUserId = currentUser?.UserId;
        if (authenticatedUserId is null)
        {
            if (requestedUserId == Guid.Empty)
            {
                throw new UnauthorizedAccessException($"Authenticated {userLabel} is required.");
            }

            return requestedUserId;
        }

        if (allowAdmin && currentUser!.Roles.Contains("Admin", StringComparer.OrdinalIgnoreCase))
        {
            return requestedUserId == Guid.Empty ? authenticatedUserId.Value : requestedUserId;
        }

        if (requestedUserId != Guid.Empty && requestedUserId != authenticatedUserId.Value)
        {
            throw new UnauthorizedAccessException($"The {userLabel} in the request does not match the authenticated user.");
        }

        return authenticatedUserId.Value;
    }
}

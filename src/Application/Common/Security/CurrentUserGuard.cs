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
        // SECURITY: If running within an HTTP request (currentUser is injected) but unauthenticated,
        // reject immediately. Never accept a spoofed userId from the client.
        if (currentUser is not null && currentUser.UserId is null)
        {
            throw new UnauthorizedAccessException($"Authenticated {userLabel} is required.");
        }

        var authenticatedUserId = currentUser?.UserId ?? requestedUserId;
        if (authenticatedUserId == Guid.Empty)
        {
            throw new UnauthorizedAccessException($"Authenticated {userLabel} is required.");
        }

        if (currentUser is not null && allowAdmin && currentUser.Roles.Contains("Admin", StringComparer.OrdinalIgnoreCase))
        {
            return requestedUserId == Guid.Empty ? authenticatedUserId : requestedUserId;
        }

        if (currentUser is not null && requestedUserId != Guid.Empty && requestedUserId != authenticatedUserId)
        {
            throw new UnauthorizedAccessException($"The {userLabel} in the request does not match the authenticated user.");
        }

        return authenticatedUserId;
    }
}

using Domain.Identity;
using MediatR;
using Microsoft.AspNetCore.Identity;

namespace Application.Identity.Commands.Register;

public class RegisterCommandHandler(UserManager<User> userManager)
    : IRequestHandler<RegisterCommand, RegisterResult>
{
    public async Task<RegisterResult> Handle(RegisterCommand request, CancellationToken cancellationToken)
    {
        var user = new User
        {
            UserName = request.Email,
            Email = request.Email,
            FullName = request.FullName,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var result = await userManager.CreateAsync(user, request.Password);

        if (!result.Succeeded)
        {
            return RegisterResult.Failure(result.Errors.Select(e => e.Description));
        }

        // Every new registration becomes a Student by default.
        var roleResult = await userManager.AddToRoleAsync(user, Roles.Student);
        if (!roleResult.Succeeded)
        {
            return RegisterResult.Failure(roleResult.Errors.Select(e => e.Description));
        }

        return RegisterResult.Success(user.Id);
    }
}

using Application.Identity.DTOs;
using Domain.Identity;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;

namespace Application.Identity.Commands.UpdateProfile;

public record UpdateProfileCommand(
    Guid UserId,
    string? FullName,
    string? AvatarUrl,
    string? Bio) : IRequest<UserDto>;

public class UpdateProfileCommandValidator : AbstractValidator<UpdateProfileCommand>
{
    public UpdateProfileCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.FullName).MaximumLength(200).When(x => x.FullName != null);
        RuleFor(x => x.AvatarUrl).MaximumLength(500).When(x => x.AvatarUrl != null);
        RuleFor(x => x.Bio).MaximumLength(2000).When(x => x.Bio != null);
    }
}

public class UpdateProfileCommandHandler(UserManager<User> userManager)
    : IRequestHandler<UpdateProfileCommand, UserDto>
{
    public async Task<UserDto> Handle(UpdateProfileCommand request, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(request.UserId.ToString());
        if (user == null)
        {
            throw new KeyNotFoundException("User not found.");
        }

        // Only update fields that are explicitly provided (not null)
        if (request.FullName != null)
            user.FullName = request.FullName;

        if (request.AvatarUrl != null)
            user.AvatarUrl = request.AvatarUrl;

        if (request.Bio != null)
            user.Bio = request.Bio;

        var result = await userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Failed to update profile: {string.Join(", ", result.Errors.Select(e => e.Description))}");
        }

        var roles = await userManager.GetRolesAsync(user);

        return new UserDto(
            user.Id,
            user.Email ?? string.Empty,
            user.FullName,
            roles.ToList(),
            user.AvatarUrl,
            user.Bio
        );
    }
}

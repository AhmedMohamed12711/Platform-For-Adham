using Domain.Identity;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;

namespace Application.Identity.Commands.ChangePassword;

public record ChangePasswordCommand(Guid UserId, string CurrentPassword, string NewPassword) : IRequest<ChangePasswordResult>;

public record ChangePasswordResult(bool Succeeded, IReadOnlyList<string> Errors)
{
    public static ChangePasswordResult Success() => new(true, []);
    public static ChangePasswordResult Failure(string error) => new(false, [error]);
    public static ChangePasswordResult Failure(IEnumerable<string> errors) => new(false, errors.ToList());
}

public class ChangePasswordCommandValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPassword).NotEmpty().MinimumLength(8).MaximumLength(100);
        RuleFor(x => x.NewPassword).NotEqual(x => x.CurrentPassword)
            .WithMessage("New password must be different from the current password.");
    }
}

public class ChangePasswordCommandHandler(UserManager<User> userManager)
    : IRequestHandler<ChangePasswordCommand, ChangePasswordResult>
{
    public async Task<ChangePasswordResult> Handle(ChangePasswordCommand request, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(request.UserId.ToString());
        if (user == null)
        {
            return ChangePasswordResult.Failure("User not found.");
        }

        var result = await userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            return ChangePasswordResult.Failure(result.Errors.Select(e => e.Description));
        }

        return ChangePasswordResult.Success();
    }
}

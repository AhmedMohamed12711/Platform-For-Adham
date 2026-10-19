using FluentValidation;
using MediatR;

namespace Application.Identity.Commands.ResetPassword;

public record ResetPasswordCommand(string Email, string OtpCode, string NewPassword) : IRequest<ResetPasswordResult>;

public class ResetPasswordCommandValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.OtpCode).NotEmpty().Length(6).Matches("^[0-9]+$").WithMessage("OTP code must be 6 digits.");
        RuleFor(x => x.NewPassword).NotEmpty().MinimumLength(8).MaximumLength(100);
    }
}

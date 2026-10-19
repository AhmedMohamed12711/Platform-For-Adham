using Application.Common.Interfaces;
using Domain.Identity;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Application.Identity.Commands.ResetPassword;

public class ResetPasswordCommandHandler(
    UserManager<User> userManager,
    IIdentityDbContext dbContext)
    : IRequestHandler<ResetPasswordCommand, ResetPasswordResult>
{
    public async Task<ResetPasswordResult> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByEmailAsync(request.Email);
        if (user == null)
        {
            return ResetPasswordResult.Failure("Invalid request.");
        }

        var otp = await dbContext.PasswordResetOtps
            .Where(x => x.UserId == user.Id)
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (otp == null)
        {
            return ResetPasswordResult.Failure("No active password reset request found. Please request a new OTP.");
        }

        if (otp.IsUsed)
        {
            return ResetPasswordResult.Failure("This OTP code has already been used.");
        }

        if (DateTime.UtcNow > otp.ExpiresAt)
        {
            return ResetPasswordResult.Failure("This OTP code has expired. Please request a new code.");
        }

        if (otp.FailedAttempts >= 5)
        {
            otp.IsUsed = true;
            await dbContext.SaveChangesAsync(cancellationToken);
            return ResetPasswordResult.Failure("Too many failed attempts. This OTP code has been invalidated. Please request a new code.");
        }

        if (otp.Code != request.OtpCode)
        {
            otp.FailedAttempts++;
            if (otp.FailedAttempts >= 5)
            {
                otp.IsUsed = true;
            }
            await dbContext.SaveChangesAsync(cancellationToken);
            return ResetPasswordResult.Failure("Invalid OTP code.");
        }

        // OTP is valid
        otp.IsUsed = true;
        await dbContext.SaveChangesAsync(cancellationToken);

        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var resetResult = await userManager.ResetPasswordAsync(user, token, request.NewPassword);

        if (!resetResult.Succeeded)
        {
            return ResetPasswordResult.Failure(resetResult.Errors.Select(e => e.Description));
        }

        return ResetPasswordResult.Success("Password reset successfully. You can now login with your new password.");
    }
}

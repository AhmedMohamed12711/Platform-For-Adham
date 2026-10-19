using System.Security.Cryptography;
using Application.Common.Interfaces;
using Domain.Identity;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Application.Identity.Commands.ForgotPassword;

public class ForgotPasswordCommandHandler(
    UserManager<User> userManager,
    IIdentityDbContext dbContext,
    IEmailSender emailSender)
    : IRequestHandler<ForgotPasswordCommand, ForgotPasswordResult>
{
    public async Task<ForgotPasswordResult> Handle(ForgotPasswordCommand request, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByEmailAsync(request.Email);
        if (user == null)
        {
            // Return generic success to prevent email enumeration
            return ForgotPasswordResult.Success("If your email is registered, a password reset code has been sent.");
        }

        var now = DateTime.UtcNow;

        // Rate limiting check: Allow 1 OTP request per 60 seconds per email
        var recentOtp = await dbContext.PasswordResetOtps
            .Where(x => x.UserId == user.Id)
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (recentOtp != null && (now - recentOtp.CreatedAt).TotalSeconds < 60)
        {
            var remainingSeconds = 60 - (int)(now - recentOtp.CreatedAt).TotalSeconds;
            return ForgotPasswordResult.Failure(
                $"Rate limit exceeded. Please wait {remainingSeconds} seconds before requesting a new OTP.");
        }

        // Invalidate older unused OTPs for this user
        var activeOtps = await dbContext.PasswordResetOtps
            .Where(x => x.UserId == user.Id && !x.IsUsed)
            .ToListAsync(cancellationToken);

        foreach (var oldOtp in activeOtps)
        {
            oldOtp.IsUsed = true;
        }

        // Generate 6-digit numeric OTP code
        var otpCode = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        var expiresAt = now.AddMinutes(10); // 10 minutes validity

        var otpEntity = new PasswordResetOtp
        {
            UserId = user.Id,
            Code = otpCode,
            ExpiresAt = expiresAt,
            IsUsed = false,
            FailedAttempts = 0,
            CreatedAt = now
        };

        dbContext.PasswordResetOtps.Add(otpEntity);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Send Email
        var subject = "Password Reset Code - 3D Learning Platform";
        var body = $"""
            <div style="font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 20px; border: 1px solid #e0e0e0; border-radius: 8px;">
                <h2 style="color: #333;">3D Architecture Learning Platform</h2>
                <p>Hello <strong>{user.FullName}</strong>,</p>
                <p>You requested a password reset. Your 6-digit verification code is:</p>
                <div style="background-color: #f4f4f6; padding: 15px; text-align: center; border-radius: 6px; font-size: 28px; font-weight: bold; letter-spacing: 5px; color: #4F46E5;">
                    {otpCode}
                </div>
                <p style="margin-top: 15px; color: #666; font-size: 14px;">
                    This code will expire in <strong>10 minutes</strong>.
                </p>
                <p style="color: #999; font-size: 12px;">If you did not request this password reset, please ignore this email.</p>
            </div>
            """;

        await emailSender.SendEmailAsync(user.Email!, subject, body, cancellationToken);

        return ForgotPasswordResult.Success("Password reset OTP code sent successfully to your email.");
    }
}

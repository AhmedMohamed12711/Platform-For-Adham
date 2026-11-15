using System.Security.Claims;
using Application.Identity.Commands.ChangePassword;
using Application.Identity.Commands.ForgotPassword;
using Application.Identity.Commands.Login;
using Application.Identity.Commands.RefreshToken;
using Application.Identity.Commands.Register;
using Application.Identity.Commands.ResetPassword;
using Application.Identity.Commands.UpdateProfile;
using Application.Identity.Queries.GetCurrentUser;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController(ISender mediator) : ControllerBase
{
    private Guid? GetUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(claim, out var id) ? id : null;
    }

    /// <summary>
    /// Register a new user (default role: Student).
    /// </summary>
    [HttpPost("register")]
    [EnableRateLimiting("AuthLimiter")]
    public async Task<IActionResult> Register([FromBody] RegisterCommand command)
    {
        var result = await mediator.Send(command);
        if (!result.Succeeded)
        {
            return BadRequest(new { result.Errors });
        }

        return Ok(new { result.UserId, Message = "Registration successful." });
    }

    /// <summary>
    /// Authenticate user and receive JWT access token + refresh token.
    /// </summary>
    [HttpPost("login")]
    [EnableRateLimiting("AuthLimiter")]
    public async Task<IActionResult> Login([FromBody] LoginCommand command)
    {
        var result = await mediator.Send(command);
        if (!result.Succeeded)
        {
            return Unauthorized(new { result.Errors });
        }

        return Ok(result);
    }

    /// <summary>
    /// Refresh the access token using a valid refresh token (rotation).
    /// </summary>
    [HttpPost("refresh")]
    [EnableRateLimiting("AuthLimiter")]
    public async Task<IActionResult> RefreshToken([FromBody] RefreshTokenCommand command)
    {
        var result = await mediator.Send(command);
        if (!result.Succeeded)
        {
            return Unauthorized(new { result.Errors });
        }

        return Ok(result);
    }

    /// <summary>
    /// Revoke a refresh token (logout / stolen-token invalidation).
    /// </summary>
    [HttpPost("revoke")]
    [Authorize]
    public async Task<IActionResult> RevokeToken([FromBody] RevokeTokenCommand command)
    {
        var result = await mediator.Send(command);
        if (!result)
        {
            return BadRequest(new { Message = "Token not found or already revoked." });
        }

        return Ok(new { Message = "Token revoked successfully." });
    }

    /// <summary>
    /// Request password reset OTP (Rate Limited).
    /// </summary>
    [HttpPost("forgot-password")]
    [EnableRateLimiting("OtpLimiter")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordCommand command)
    {
        var result = await mediator.Send(command);
        if (!result.Succeeded)
        {
            return BadRequest(new { result.Errors });
        }

        return Ok(result);
    }

    /// <summary>
    /// Verify 6-digit OTP code and set new password.
    /// </summary>
    [HttpPost("reset-password")]
    [EnableRateLimiting("OtpLimiter")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordCommand command)
    {
        var result = await mediator.Send(command);
        if (!result.Succeeded)
        {
            return BadRequest(new { result.Errors });
        }

        return Ok(result);
    }

    /// <summary>
    /// Get authenticated user details.
    /// </summary>
    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> GetCurrentUser()
    {
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized();
        }

        var user = await mediator.Send(new GetCurrentUserQuery(userId.Value));
        if (user == null)
        {
            return NotFound();
        }

        return Ok(user);
    }

    public record ChangePasswordRequest(string CurrentPassword, string NewPassword);

    /// <summary>
    /// Change current user's password (requires old password).
    /// </summary>
    [HttpPut("me/password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized();
        }

        var command = new ChangePasswordCommand(userId.Value, request.CurrentPassword, request.NewPassword);
        var result = await mediator.Send(command);

        if (!result.Succeeded)
        {
            return BadRequest(new { result.Errors });
        }

        return Ok(new { Message = "Password changed successfully." });
    }

    public record UpdateProfileRequest(string? FullName, string? AvatarUrl, string? Bio);

    /// <summary>
    /// Update current user's profile (FullName, AvatarUrl, Bio). Only provided fields are updated.
    /// </summary>
    [HttpPut("me")]
    [Authorize]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request)
    {
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized();
        }

        var command = new UpdateProfileCommand(userId.Value, request.FullName, request.AvatarUrl, request.Bio);
        var result = await mediator.Send(command);

        return Ok(result);
    }
}

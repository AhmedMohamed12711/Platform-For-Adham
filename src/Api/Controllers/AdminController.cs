using Application.Admin.Commands;
using Application.Admin.Queries;
using Application.Catalog.Commands.ArchiveCourse;
using Application.Catalog.Commands.ModerateReview;
using Application.Cms.Commands;
using Domain.Catalog;
using Domain.Identity;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = Roles.Admin)]
public class AdminController(ISender mediator) : ControllerBase
{
    /// <summary>
    /// Get global admin dashboard analytics (revenue, users, courses, sales).
    /// </summary>
    [HttpGet("statistics")]
    public async Task<IActionResult> GetStatistics()
    {
        var query = new GetAdminStatisticsQuery();
        var result = await mediator.Send(query);
        return Ok(result);
    }

    /// <summary>
    /// List courses awaiting approval or draft status.
    /// </summary>
    [HttpGet("courses/pending")]
    public async Task<IActionResult> GetPendingCourses()
    {
        var query = new GetPendingCoursesQuery();
        var result = await mediator.Send(query);
        return Ok(result);
    }

    public record ApproveRequest(bool Approve, string? RejectionReason = null);

    /// <summary>
    /// Approve or reject a course submission.
    /// </summary>
    [HttpPut("courses/{id:guid}/approve")]
    public async Task<IActionResult> ApproveCourse(Guid id, [FromBody] ApproveRequest request)
    {
        var command = new ApproveCourseCommand(id, request.Approve, request.RejectionReason);
        var result = await mediator.Send(command);
        return Ok(result);
    }

    /// <summary>
    /// Admin archive a course.
    /// </summary>
    [HttpDelete("courses/{id:guid}")]
    public async Task<IActionResult> ArchiveCourse(Guid id)
    {
        await mediator.Send(new ArchiveCourseCommand(id, Guid.Empty, IsAdmin: true));
        return Ok(new { Message = "Course archived by admin." });
    }

    // ─── Review Moderation ─────────────────────────────────────────────────

    /// <summary>
    /// Get all reviews pending moderation.
    /// </summary>
    [HttpGet("reviews/pending")]
    public async Task<IActionResult> GetPendingReviews()
    {
        var reviews = await mediator.Send(new GetPendingReviewsQuery());
        return Ok(reviews);
    }

    public record ModerateReviewRequest(ReviewModerationStatus Status);

    /// <summary>
    /// Approve or reject a review.
    /// </summary>
    [HttpPut("reviews/{id:guid}/moderate")]
    public async Task<IActionResult> ModerateReview(Guid id, [FromBody] ModerateReviewRequest request)
    {
        await mediator.Send(new ModerateReviewCommand(id, request.Status));
        return Ok(new { Message = $"Review status updated to {request.Status}." });
    }

    // ─── User Management ───────────────────────────────────────────────────

    /// <summary>List users with search and role filter.</summary>
    [HttpGet("users")]
    public async Task<IActionResult> GetUsers(
        [FromQuery] string? search,
        [FromQuery] string? role,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var result = await mediator.Send(new GetUsersQuery(search, role, page, pageSize), ct);
        return Ok(result);
    }

    public record UpdateRolesRequest(List<string> Roles);

    /// <summary>Update user roles.</summary>
    [HttpPut("users/{id:guid}/roles")]
    public async Task<IActionResult> UpdateUserRoles(Guid id, [FromBody] UpdateRolesRequest req, CancellationToken ct)
    {
        var result = await mediator.Send(new UpdateUserRolesCommand(id, req.Roles), ct);
        return result.Succeeded ? Ok(new { message = result.Message }) : BadRequest(new { errors = result.Errors });
    }

    public record ToggleLockRequest(bool Lock);

    /// <summary>Lock or unlock a user account.</summary>
    [HttpPut("users/{id:guid}/lock")]
    public async Task<IActionResult> ToggleUserLock(Guid id, [FromBody] ToggleLockRequest req, CancellationToken ct)
    {
        var result = await mediator.Send(new ToggleUserLockCommand(id, req.Lock), ct);
        return result.Succeeded ? Ok(new { message = result.Message }) : BadRequest(new { message = result.Message });
    }

    // ─── CMS Home Page ─────────────────────────────────────────────────────

    /// <summary>Update home page content (hero, announcements, testimonials).</summary>
    [HttpPut("cms/home")]
    public async Task<IActionResult> UpdateHomePage([FromBody] UpdateHomePageCommand command, CancellationToken ct)
    {
        var result = await mediator.Send(command, ct);
        return Ok(result);
    }
}

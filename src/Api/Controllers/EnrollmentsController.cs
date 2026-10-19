using Application.Learning.Queries.Dashboard;
using Application.Payments.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace Api.Controllers;

[ApiController]
[Route("api/enrollments")]
[Authorize]
public class EnrollmentsController(ISender sender) : ControllerBase
{
    private Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>Get all enrolled courses for current student.</summary>
    [HttpGet]
    public async Task<IActionResult> GetMyEnrollments(CancellationToken ct)
    {
        var enrollments = await sender.Send(new GetMyEnrollmentsQuery(CurrentUserId), ct);
        return Ok(enrollments);
    }

    /// <summary>Check if the current student is enrolled in a specific course.</summary>
    [HttpGet("{courseId:guid}/check")]
    public async Task<IActionResult> IsEnrolled(Guid courseId, CancellationToken ct)
    {
        var isEnrolled = await sender.Send(new IsEnrolledQuery(CurrentUserId, courseId), ct);
        return Ok(new { isEnrolled });
    }

    /// <summary>Student learning dashboard — courses, progress, certificates, activity.</summary>
    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard(CancellationToken ct)
    {
        var dashboard = await sender.Send(new GetStudentDashboardQuery(CurrentUserId), ct);
        return Ok(dashboard);
    }

}

using Application.Payments.Commands.Coupons;
using Application.Payments.Commands.Enrollments;
using Application.Payments.DTOs;
using Application.Payments.Queries;
using Domain.Payments;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/admin/coupons")]
[Authorize(Roles = "Admin")]
public class AdminCouponsController(ISender sender) : ControllerBase
{
    /// <summary>List all coupons.</summary>
    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct)
    {
        var coupons = await sender.Send(new GetAllCouponsQuery(), ct);
        return Ok(coupons);
    }

    /// <summary>Create a new coupon.</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateCouponRequest req, CancellationToken ct)
    {
        var coupon = await sender.Send(new CreateCouponCommand(
            req.Code, req.DiscountType, req.Value, req.ExpiryDate, req.MaxUses), ct);
        return Created($"api/admin/coupons/{coupon.Id}", coupon);
    }

    /// <summary>Enable or disable a coupon.</summary>
    [HttpPatch("{id:guid}/toggle")]
    public async Task<IActionResult> Toggle(Guid id, [FromBody] ToggleCouponRequest req, CancellationToken ct)
    {
        var success = await sender.Send(new ToggleCouponCommand(id, req.IsActive), ct);
        return success ? Ok(new { message = $"Coupon {(req.IsActive ? "activated" : "deactivated")}." }) : NotFound();
    }

    /// <summary>Delete a coupon.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var success = await sender.Send(new DeleteCouponCommand(id), ct);
        return success ? NoContent() : NotFound();
    }
}

[ApiController]
[Route("api/admin/enrollments")]
[Authorize(Roles = "Admin")]
public class AdminEnrollmentsController(ISender sender) : ControllerBase
{
    /// <summary>Get all enrollments for a specific student.</summary>
    [HttpGet("student/{studentId:guid}")]
    public async Task<IActionResult> GetStudentEnrollments(Guid studentId, CancellationToken ct)
    {
        var enrollments = await sender.Send(new GetStudentEnrollmentsQuery(studentId), ct);
        return Ok(enrollments);
    }

    /// <summary>Admin-grant enrollment in a course to a student.</summary>
    [HttpPost]
    public async Task<IActionResult> GrantEnrollment([FromBody] GrantEnrollmentRequest req, CancellationToken ct)
    {
        var enrollmentId = await sender.Send(new AdminGrantEnrollmentCommand(
            req.StudentId, req.CourseId, req.CourseTitle, req.CourseSlug, req.ExpiresAt), ct);
        return Created($"api/admin/enrollments/{enrollmentId}", new { enrollmentId });
    }

    /// <summary>Revoke a student's enrollment.</summary>
    [HttpDelete("student/{studentId:guid}/course/{courseId:guid}")]
    public async Task<IActionResult> RevokeEnrollment(Guid studentId, Guid courseId, CancellationToken ct)
    {
        var success = await sender.Send(new RevokeEnrollmentCommand(studentId, courseId), ct);
        return success ? NoContent() : NotFound();
    }
}

public record CreateCouponRequest(
    string Code,
    DiscountType DiscountType,
    decimal Value,
    DateTime? ExpiryDate,
    int? MaxUses
);

public record ToggleCouponRequest(bool IsActive);

public record GrantEnrollmentRequest(
    Guid StudentId,
    Guid CourseId,
    string CourseTitle,
    string CourseSlug,
    DateTime? ExpiresAt
);

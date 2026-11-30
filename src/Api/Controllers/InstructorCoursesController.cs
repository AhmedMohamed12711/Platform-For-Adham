using System.Security.Claims;
using Application.Catalog.Commands.AddLesson;
using Application.Catalog.Commands.AddSection;
using Application.Catalog.Commands.ArchiveCourse;
using Application.Catalog.Commands.CreateCourse;
using Application.Catalog.Commands.ManageAssets;
using Application.Catalog.Commands.ManageSections;
using Application.Catalog.Commands.CourseStatus;
using Application.Catalog.Commands.UpdateCourse;
using Application.Catalog.Queries.GetInstructorCourses;
using Application.Catalog.Queries.InstructorDashboard;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/instructor/courses")]
[Authorize(Roles = "Instructor,Admin")]
public class InstructorCoursesController(ISender mediator) : ControllerBase
{
    private Guid GetUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private string GetUserName() => User.FindFirstValue("name") ?? User.FindFirstValue(ClaimTypes.Email) ?? "Instructor";

    /// <summary>
    /// Create a new course draft.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> CreateCourse([FromBody] CreateCourseRequest request)
    {
        var instructorId = GetUserId();
        var instructorName = GetUserName();

        var command = new CreateCourseCommand(
            instructorId,
            instructorName,
            request.Title,
            request.Subtitle,
            request.Description,
            request.CategoryId,
            request.Level,
            request.Price,
            request.DiscountPrice,
            request.SoftwareTagIds,
            request.ThumbnailUrl,
            request.PreviewVideoUrl,
            request.SceneImageUrl,
            request.SceneFileStorageKey,
            request.SceneFileName,
            request.SceneFileSizeBytes
        );

        var courseId = await mediator.Send(command);
        return CreatedAtAction("GetMyCourses", new { id = courseId }, new { CourseId = courseId, Message = "Course draft created successfully." });
    }

    /// <summary>
    /// Update an existing course (partial update — only provided fields change).
    /// </summary>
    [HttpPut("{courseId:guid}")]
    public async Task<IActionResult> UpdateCourse(Guid courseId, [FromBody] UpdateCourseRequest request)
    {
        var instructorId = GetUserId();
        var command = new UpdateCourseCommand(
            courseId, instructorId,
            request.Title, request.Subtitle, request.Description,
            request.CategoryId, request.Level, request.Price, request.DiscountPrice,
            request.SoftwareTagIds, request.ThumbnailUrl, request.PreviewVideoUrl,
            request.SceneImageUrl, request.SceneFileStorageKey, request.SceneFileName, request.SceneFileSizeBytes
        );
        await mediator.Send(command);
        return Ok(new { Message = "Course updated successfully." });
    }

    /// <summary>
    /// Archive a course (soft-delete).
    /// </summary>
    [HttpDelete("{courseId:guid}")]
    public async Task<IActionResult> ArchiveCourse(Guid courseId)
    {
        var instructorId = GetUserId();
        await mediator.Send(new ArchiveCourseCommand(courseId, instructorId));
        return Ok(new { Message = "Course archived successfully." });
    }

    /// <summary>
    /// Get all courses created by the current instructor.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetMyCourses()
    {
        var instructorId = GetUserId();
        var courses = await mediator.Send(new GetInstructorCoursesQuery(instructorId));
        return Ok(courses);
    }

    /// <summary>
    /// Add a new section to an existing course.
    /// </summary>
    [HttpPost("{courseId:guid}/sections")]
    public async Task<IActionResult> AddSection(Guid courseId, [FromBody] AddSectionRequest request)
    {
        var instructorId = GetUserId();
        var command = new AddSectionCommand(courseId, instructorId, request.Title, request.Order);
        var sectionId = await mediator.Send(command);
        return Ok(new { SectionId = sectionId, Message = "Section added successfully." });
    }

    /// <summary>
    /// Update a section (title, order).
    /// </summary>
    [HttpPut("sections/{sectionId:guid}")]
    public async Task<IActionResult> UpdateSection(Guid sectionId, [FromBody] UpdateSectionRequest request)
    {
        var instructorId = GetUserId();
        await mediator.Send(new UpdateSectionCommand(sectionId, instructorId, request.Title, request.Order));
        return Ok(new { Message = "Section updated successfully." });
    }

    /// <summary>
    /// Delete a section and its lessons.
    /// </summary>
    [HttpDelete("sections/{sectionId:guid}")]
    public async Task<IActionResult> DeleteSection(Guid sectionId)
    {
        var instructorId = GetUserId();
        await mediator.Send(new DeleteSectionCommand(sectionId, instructorId));
        return Ok(new { Message = "Section deleted successfully." });
    }

    /// <summary>
    /// Add a new lesson to a section.
    /// </summary>
    [HttpPost("sections/{sectionId:guid}/lessons")]
    public async Task<IActionResult> AddLesson(Guid sectionId, [FromBody] AddLessonRequest request)
    {
        var instructorId = GetUserId();
        var command = new AddLessonCommand(
            sectionId, instructorId,
            request.Title, request.VideoUrl, request.DurationMinutes,
            request.IsPreview, request.Order, request.Type, request.ContentText
        );
        var lessonId = await mediator.Send(command);
        return Ok(new { LessonId = lessonId, Message = "Lesson added successfully." });
    }

    /// <summary>
    /// Update a lesson.
    /// </summary>
    [HttpPut("lessons/{lessonId:guid}")]
    public async Task<IActionResult> UpdateLesson(Guid lessonId, [FromBody] UpdateLessonRequest request)
    {
        var instructorId = GetUserId();
        var command = new UpdateLessonCommand(
            lessonId, instructorId,
            request.Title, request.VideoUrl, request.DurationMinutes,
            request.IsPreview, request.Order, request.Type, request.ContentText
        );
        await mediator.Send(command);
        return Ok(new { Message = "Lesson updated successfully." });
    }

    /// <summary>
    /// Delete a lesson.
    /// </summary>
    [HttpDelete("lessons/{lessonId:guid}")]
    public async Task<IActionResult> DeleteLesson(Guid lessonId)
    {
        var instructorId = GetUserId();
        await mediator.Send(new DeleteLessonCommand(lessonId, instructorId));
        return Ok(new { Message = "Lesson deleted successfully." });
    }

    /// <summary>
    /// Add a downloadable asset to a lesson.
    /// </summary>
    [HttpPost("lessons/{lessonId:guid}/assets")]
    public async Task<IActionResult> AddLessonAsset(Guid lessonId, [FromBody] AddAssetRequest request)
    {
        var instructorId = GetUserId();
        var command = new AddLessonAssetCommand(
            lessonId, instructorId,
            request.FileName, request.StorageKey, request.SizeBytes, request.AllowedDownload
        );
        var assetId = await mediator.Send(command);
        return Ok(new { AssetId = assetId, Message = "Asset added successfully." });
    }

    /// <summary>
    /// Delete a lesson asset.
    /// </summary>
    [HttpDelete("assets/{assetId:guid}")]
    public async Task<IActionResult> DeleteLessonAsset(Guid assetId)
    {
        var instructorId = GetUserId();
        await mediator.Send(new DeleteLessonAssetCommand(assetId, instructorId));
        return Ok(new { Message = "Asset deleted successfully." });
    }

    /// <summary>
    /// Get assets for a lesson (only for courses owned by the current instructor).
    /// </summary>
    [HttpGet("lessons/{lessonId:guid}/assets")]
    public async Task<IActionResult> GetLessonAssets(Guid lessonId)
    {
        var instructorId = GetUserId();
        var assets = await mediator.Send(new GetLessonAssetsQuery(lessonId, instructorId, IsAdmin: false));
        return Ok(assets);
    }

    /// <summary>
    /// Submit course draft for Admin review.
    /// </summary>
    [HttpPut("{courseId:guid}/submit")]
    public async Task<IActionResult> SubmitForReview(Guid courseId)
    {
        var instructorId = GetUserId();
        var success = await mediator.Send(new SubmitCourseForReviewCommand(courseId, instructorId));
        if (!success) return NotFound();

        return Ok(new { Message = "Course submitted for admin review successfully." });
    }

    /// <summary>
    /// Instructor analytics dashboard — courses, revenue, students, reviews.
    /// </summary>
    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard(CancellationToken ct)
    {
        var dashboard = await mediator.Send(new GetInstructorDashboardQuery(GetUserId()), ct);
        return Ok(dashboard);
    }
}

public record CreateCourseRequest(
    string Title,
    string Subtitle,
    string Description,
    Guid CategoryId,
    Domain.Catalog.CourseLevel Level,
    decimal Price,
    decimal? DiscountPrice,
    List<Guid> SoftwareTagIds,
    string? ThumbnailUrl = null,
    string? PreviewVideoUrl = null,
    string? SceneImageUrl = null,
    string? SceneFileStorageKey = null,
    string? SceneFileName = null,
    long? SceneFileSizeBytes = null
);

public record UpdateCourseRequest(
    string? Title = null,
    string? Subtitle = null,
    string? Description = null,
    Guid? CategoryId = null,
    Domain.Catalog.CourseLevel? Level = null,
    decimal? Price = null,
    decimal? DiscountPrice = null,
    List<Guid>? SoftwareTagIds = null,
    string? ThumbnailUrl = null,
    string? PreviewVideoUrl = null,
    string? SceneImageUrl = null,
    string? SceneFileStorageKey = null,
    string? SceneFileName = null,
    long? SceneFileSizeBytes = null
);

public record AddSectionRequest(string Title, int Order);
public record UpdateSectionRequest(string? Title = null, int? Order = null);

public record AddLessonRequest(
    string Title,
    string? VideoUrl,
    int DurationMinutes,
    bool IsPreview,
    int Order,
    Domain.Catalog.LessonType Type = Domain.Catalog.LessonType.Video,
    string? ContentText = null
);

public record UpdateLessonRequest(
    string? Title = null,
    string? VideoUrl = null,
    int? DurationMinutes = null,
    bool? IsPreview = null,
    int? Order = null,
    Domain.Catalog.LessonType? Type = null,
    string? ContentText = null
);

public record AddAssetRequest(string FileName, string StorageKey, long SizeBytes, bool AllowedDownload = true);

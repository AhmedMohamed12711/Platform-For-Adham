using Application.Catalog.Queries.GetCourseBySlug;
using Application.Catalog.Queries.GetCourseReviews;
using Application.Catalog.Queries.GetPublishedCourses;
using Application.Catalog.Queries.Instructors;
using Application.Catalog.Queries.PreviewLesson;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CoursesController(ISender mediator) : ControllerBase
{
    /// <summary>
    /// Search, filter, and page published courses.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetPublishedCourses([FromQuery] GetPublishedCoursesQuery query)
    {
        var result = await mediator.Send(query);
        return Ok(result);
    }

    /// <summary>
    /// Get course details page by unique slug.
    /// </summary>
    [HttpGet("{slug}")]
    public async Task<IActionResult> GetCourseBySlug(string slug)
    {
        var course = await mediator.Send(new GetCourseBySlugQuery(slug));
        if (course == null)
        {
            return NotFound(new { Message = $"Course with slug '{slug}' was not found." });
        }

        return Ok(course);
    }

    /// <summary>
    /// Get paginated reviews for a course (approved only).
    /// </summary>
    [HttpGet("{courseId:guid}/reviews")]
    public async Task<IActionResult> GetCourseReviews(Guid courseId, [FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        var result = await mediator.Send(new GetCourseReviewsQuery(courseId, page, pageSize));
        return Ok(result);
    }

    /// <summary>
    /// Get preview lesson playback URL (no authentication required).
    /// Visitors can watch preview lessons without logging in.
    /// </summary>
    [HttpGet("{slug}/preview/{lessonId:guid}")]
    public async Task<IActionResult> GetPreviewLesson(string slug, Guid lessonId)
    {
        var result = await mediator.Send(new GetPreviewLessonQuery(slug, lessonId));
        if (result == null)
        {
            return NotFound(new { Message = "Preview lesson not found or this lesson is not available for preview." });
        }

        return Ok(result);
    }
}

[ApiController]
[Route("api/[controller]")]
public class InstructorsController(ISender mediator) : ControllerBase
{
    /// <summary>
    /// List all instructors with published courses.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetInstructors()
    {
        var instructors = await mediator.Send(new GetInstructorsQuery());
        return Ok(instructors);
    }

    /// <summary>
    /// Get instructor public profile with their published courses.
    /// </summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetInstructorProfile(Guid id)
    {
        var profile = await mediator.Send(new GetInstructorProfileQuery(id));
        if (profile == null)
        {
            return NotFound(new { Message = "Instructor not found." });
        }

        return Ok(profile);
    }
}

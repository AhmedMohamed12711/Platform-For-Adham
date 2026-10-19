using System.Security.Claims;
using Application.Community.Commands;
using Application.Community.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CommunityController(ISender mediator) : ControllerBase
{
    private Guid GetUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return claim != null ? Guid.Parse(claim) : Guid.Empty;
    }

    private string GetUserName() => User.Identity?.Name ?? "Anonymous";
    private string GetUserRole() => User.FindFirstValue(ClaimTypes.Role) ?? "Student";

    public record CreatePostRequest(Guid CourseId, Guid? LessonId, string Title, string Content);

    /// <summary>
    /// Create a new Q&A discussion post in a course.
    /// </summary>
    [HttpPost("posts")]
    [Authorize]
    public async Task<IActionResult> CreatePost([FromBody] CreatePostRequest request)
    {
        var authorId = GetUserId();
        var authorName = GetUserName();
        var authorRole = GetUserRole();

        var command = new CreateDiscussionPostCommand(
            authorId,
            authorName,
            authorRole,
            request.CourseId,
            request.LessonId,
            request.Title,
            request.Content
        );

        var result = await mediator.Send(command);
        return Ok(result);
    }

    /// <summary>
    /// List discussion posts and replies for a course.
    /// </summary>
    [HttpGet("courses/{courseId:guid}/posts")]
    [AllowAnonymous]
    public async Task<IActionResult> GetCourseDiscussions(Guid courseId, [FromQuery] Guid? lessonId)
    {
        var query = new GetCourseDiscussionsQuery(courseId, lessonId);
        var result = await mediator.Send(query);
        return Ok(result);
    }

    public record AddReplyRequest(string Content);

    /// <summary>
    /// Reply to a discussion post.
    /// </summary>
    [HttpPost("posts/{postId:guid}/replies")]
    [Authorize]
    public async Task<IActionResult> AddReply(Guid postId, [FromBody] AddReplyRequest request)
    {
        var authorId = GetUserId();
        var authorName = GetUserName();
        var authorRole = GetUserRole();

        var command = new AddDiscussionReplyCommand(
            authorId,
            authorName,
            authorRole,
            postId,
            request.Content
        );

        var result = await mediator.Send(command);
        return Ok(result);
    }
}

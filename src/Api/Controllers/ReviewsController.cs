using System.Security.Claims;
using Application.Catalog.Commands.CreateReview;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/courses/{courseId:guid}/reviews")]
public class ReviewsController(ISender mediator) : ControllerBase
{
    /// <summary>
    /// Post a review for a course.
    /// </summary>
    [HttpPost]
    [Authorize]
    public async Task<IActionResult> CreateReview(Guid courseId, [FromBody] CreateReviewRequest request)
    {
        var studentId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var studentName = User.FindFirstValue("name") ?? User.FindFirstValue(ClaimTypes.Email) ?? "Student";

        var command = new CreateReviewCommand(courseId, studentId, studentName, request.Rating, request.Comment);
        var reviewId = await mediator.Send(command);

        return Ok(new { ReviewId = reviewId, Message = "Review posted successfully." });
    }
}

public record CreateReviewRequest(int Rating, string Comment);

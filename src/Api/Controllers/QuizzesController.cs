using Application.Quizzes.Commands;
using Application.Quizzes.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace Api.Controllers;

[ApiController]
[Route("api/quizzes")]
[Authorize]
public class QuizzesController(ISender sender) : ControllerBase
{
    private Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>Get all quizzes for a course.</summary>
    [HttpGet("course/{courseId:guid}")]
    public async Task<IActionResult> GetCourseQuizzes(Guid courseId, CancellationToken ct)
    {
        var quizzes = await sender.Send(new GetCourseQuizzesQuery(courseId), ct);
        return Ok(quizzes);
    }

    /// <summary>Get quiz questions (enrollment-gated, answers hidden).</summary>
    [HttpGet("{quizId:guid}")]
    public async Task<IActionResult> GetQuizQuestions(Guid quizId, CancellationToken ct)
    {
        var quiz = await sender.Send(new GetQuizQuestionsQuery(quizId, CurrentUserId), ct);
        return Ok(quiz);
    }

    /// <summary>Submit quiz answers for grading.</summary>
    [HttpPost("{quizId:guid}/submit")]
    public async Task<IActionResult> SubmitQuizAttempt(
        Guid quizId,
        [FromBody] SubmitQuizRequest req,
        CancellationToken ct)
    {
        var result = await sender.Send(new SubmitQuizAttemptCommand(
            CurrentUserId, quizId, req.Answers), ct);
        return Ok(result);
    }

    /// <summary>Get student's quiz attempt history for a course.</summary>
    [HttpGet("course/{courseId:guid}/attempts")]
    public async Task<IActionResult> GetMyAttempts(Guid courseId, CancellationToken ct)
    {
        var attempts = await sender.Send(new GetMyQuizAttemptsQuery(CurrentUserId, courseId), ct);
        return Ok(attempts);
    }

    /// <summary>Create a quiz for a course (Instructor only).</summary>
    [HttpPost]
    [Authorize(Roles = "Instructor,Admin")]
    public async Task<IActionResult> CreateQuiz([FromBody] CreateQuizRequest req, CancellationToken ct)
    {
        var quiz = await sender.Send(new CreateQuizCommand(
            CurrentUserId, req.CourseId, req.Title, req.Description,
            req.PassingScorePercentage, req.MaxAttempts, req.Questions), ct);
        return Created($"api/quizzes/{quiz.Id}", quiz);
    }
}

public record SubmitQuizRequest(Dictionary<Guid, int> Answers);

public record CreateQuizRequest(
    Guid CourseId,
    string Title,
    string Description,
    int PassingScorePercentage,
    int MaxAttempts,
    List<QuizQuestionDto> Questions);

using System.Security.Claims;
using Application.Learning.Commands.Certificates;
using Application.Learning.Commands.Downloads;
using Application.Learning.Commands.Progress;
using Application.Learning.Queries.Playback;
using Application.Learning.Queries.Progress;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/progress")]
public class LearningController(ISender mediator) : ControllerBase
{
    private Guid GetUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return claim != null ? Guid.Parse(claim) : Guid.Empty;
    }

    public record RecordProgressRequest(Guid CourseId, Guid LessonId, int WatchedSeconds, bool MarkAsCompleted = false);
    public record IssueCertRequest(Guid CourseId);

    /// <summary>
    /// Record lesson watching heartbeat / completion progress.
    /// </summary>
    [HttpPost]
    [Authorize]
    public async Task<IActionResult> RecordProgress([FromBody] RecordProgressRequest request)
    {
        var studentId = GetUserId();
        var command = new RecordLessonProgressCommand(
            studentId,
            request.CourseId,
            request.LessonId,
            request.WatchedSeconds,
            request.MarkAsCompleted
        );

        var result = await mediator.Send(command);
        return Ok(result);
    }

    /// <summary>
    /// Get student's overall progress for a course.
    /// </summary>
    [HttpGet("{courseId:guid}")]
    [Authorize]
    public async Task<IActionResult> GetCourseProgress(Guid courseId)
    {
        var studentId = GetUserId();
        var query = new GetCourseProgressQuery(studentId, courseId);
        var result = await mediator.Send(query);
        return Ok(result);
    }

    /// <summary>
    /// Get secure signed video playback URL for a course lesson.
    /// The storage key is resolved server-side from the Catalog lesson - never accepted from the client.
    /// </summary>
    [HttpGet("{courseId:guid}/lessons/{lessonId:guid}/play")]
    [Authorize]
    public async Task<IActionResult> GetPlaybackUrl(
        Guid courseId,
        Guid lessonId)
    {
        var studentId = GetUserId();
        var query = new GetLessonPlaybackUrlQuery(studentId, courseId, lessonId);
        var result = await mediator.Send(query);
        return Ok(result);
    }

    public record GenerateTokenRequest(Guid CourseId, Guid LessonId, Guid AssetId);

    /// <summary>
    /// Generate a single-use, time-limited secure download token for a lesson asset.
    /// The storage key is resolved server-side from the Catalog asset - never accepted from the client.
    /// </summary>
    [HttpPost("download-token")]
    [Authorize]
    public async Task<IActionResult> GenerateDownloadToken([FromBody] GenerateTokenRequest request)
    {
        var userId = GetUserId();
        var command = new GenerateDownloadTokenCommand(userId, request.CourseId, request.LessonId, request.AssetId);
        var result = await mediator.Send(command);
        return Ok(result);
    }

    /// <summary>
    /// Generate a single-use, time-limited secure download token for a course's Scene archive (.zip / .rar).
    /// </summary>
    [HttpPost("courses/{courseId:guid}/scene-download-token")]
    [Authorize]
    public async Task<IActionResult> GenerateSceneDownloadToken(Guid courseId)
    {
        var userId = GetUserId();
        var isAdmin = User.IsInRole("Admin");
        var command = new GenerateCourseSceneDownloadTokenCommand(userId, courseId, isAdmin);
        var result = await mediator.Send(command);
        return Ok(result);
    }

    /// <summary>
    /// Download asset resource using a valid download token.
    /// The token is single-use and expires after 15 minutes.
    /// </summary>
    [HttpGet("download/{tokenId:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> DownloadFile(Guid tokenId)
    {
        var query = new ValidateDownloadTokenQuery(tokenId);
        var result = await mediator.Send(query);

        if (!result.IsValid || string.IsNullOrEmpty(result.SignedUrl))
        {
            return BadRequest(new { Message = "Download token is invalid or has expired." });
        }

        // For LocalDiskFileStorage: SignedUrl contains the absolute disk path.
        // Stream the file directly to the response.
        // For cloud storage (S3/R2): SignedUrl is a real HTTP URL - redirect instead.
        if (System.IO.File.Exists(result.SignedUrl))
        {
            var contentType = GetContentType(result.FileName ?? result.SignedUrl);
            var fileName = result.FileName ?? System.IO.Path.GetFileName(result.SignedUrl);
            return PhysicalFile(result.SignedUrl, contentType, fileName);
        }

        // Fallback: treat as a redirect URL (cloud CDN / S3 signed URL)
        return Redirect(result.SignedUrl);
    }

    private static string GetContentType(string fileName)
    {
        return System.IO.Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".mp4" => "video/mp4",
            ".zip" => "application/zip",
            ".rar" => "application/vnd.rar",
            ".7z" => "application/x-7z-compressed",
            ".fbx" => "application/octet-stream",
            ".obj" => "model/obj",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => "application/octet-stream"
        };
    }

    /// <summary>
    /// Issue course completion certificate for student.
    /// </summary>
    [HttpPost("{courseId:guid}/certificate")]
    [Authorize]
    public async Task<IActionResult> IssueCertificate(Guid courseId)
    {
        var studentId = GetUserId();
        var studentName = User.FindFirstValue("name") ?? User.FindFirstValue(ClaimTypes.Email) ?? "Student";
        var result = await mediator.Send(new IssueCertificateCommand(studentId, courseId, studentName));
        return Ok(result);
    }

    /// <summary>
    /// Public verification endpoint for course completion certificates.
    /// </summary>
    [HttpGet("/api/certificates/{code}/verify")]
    [AllowAnonymous]
    public async Task<IActionResult> VerifyCertificate(string code)
    {
        var result = await mediator.Send(new VerifyCertificateQuery(code));

        if (result == null || !result.IsValid)
        {
            return NotFound(new { Message = "Certificate verification failed. Invalid code." });
        }

        return Ok(result);
    }

    /// <summary>
    /// Download course completion certificate as PDF.
    /// </summary>
    [HttpGet("/api/certificates/{code}/pdf")]
    [AllowAnonymous]
    public async Task<IActionResult> DownloadCertificatePdf(string code)
    {
        var result = await mediator.Send(new GetCertificatePdfQuery(code));
        if (result == null)
        {
            return NotFound(new { Message = "Certificate not found." });
        }

        return File(result.PdfBytes, "application/pdf", result.FileName);
    }
}

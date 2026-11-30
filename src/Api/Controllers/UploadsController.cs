using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using System.IO;

namespace Api.Controllers;

[ApiController]
[Route("api/uploads")]
[Authorize]
public class UploadsController(IWebHostEnvironment env, IConfiguration configuration) : ControllerBase
{
    private static readonly HashSet<string> AllowedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".gif"
    };

    private static readonly HashSet<string> AllowedAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".pdf", ".blend", ".max", ".fbx", ".obj", ".c4d",
        ".jpg", ".jpeg", ".png", ".psd", ".txt", ".mp4"
    };

    private static readonly HashSet<string> AllowedSceneExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar"
    };

    /// <summary>
    /// Upload an image (course thumbnail, user avatar, blog image). Max 5MB.
    /// Images are stored publicly under wwwroot/uploads/images.
    /// </summary>
    [HttpPost("image")]
    [Consumes("multipart/form-data")]
    [EnableRateLimiting("UploadLimiter")]
    public async Task<IActionResult> UploadImage(IFormFile file, CancellationToken ct)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "No file provided." });

        if (file.Length > 5 * 1024 * 1024)
            return BadRequest(new { message = "Image size exceeds 5MB limit." });

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedImageExtensions.Contains(ext))
            return BadRequest(new { message = "Invalid image type. Allowed: JPG, PNG, WEBP, GIF." });

        var webRoot = env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var targetDir = Path.Combine(webRoot, "uploads", "images");
        Directory.CreateDirectory(targetDir);

        var fileName = $"{Guid.NewGuid():N}{ext}";
        var filePath = Path.Combine(targetDir, fileName);

        await using (var stream = new FileStream(filePath, FileMode.Create))
        {
            await file.CopyToAsync(stream, ct);
        }

        var url = $"/uploads/images/{fileName}";
        return Ok(new { url, fileName = file.FileName, sizeBytes = file.Length });
    }

    /// <summary>
    /// Upload course asset/project file (ZIP, RAR, 3D files, PDF, MP4). Max 200MB.
    /// Assets are stored in PRIVATE storage (App_Data/storage) - NOT under wwwroot.
    /// Access is controlled via authenticated download tokens (/api/progress/download-token).
    /// </summary>
    [HttpPost("asset")]
    [Authorize(Roles = "Instructor,Admin")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(209715200)] // 200 MB
    [EnableRateLimiting("UploadLimiter")]
    public async Task<IActionResult> UploadAsset(IFormFile file, CancellationToken ct)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "No file provided." });

        if (file.Length > 200 * 1024 * 1024)
            return BadRequest(new { message = "File size exceeds 200MB limit." });

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedAssetExtensions.Contains(ext))
            return BadRequest(new { message = $"File format '{ext}' is not supported." });

        // SECURITY: Store assets in private App_Data/storage - never in wwwroot.
        // Files here are NOT accessible via static file middleware.
        var basePath = configuration["FileStorage:BasePath"]
            ?? Path.Combine(AppContext.BaseDirectory, "App_Data", "storage");
        Directory.CreateDirectory(basePath);

        var storageKey = $"assets/{Guid.NewGuid():N}{ext}";
        var filePath = Path.Combine(basePath, storageKey.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

        await using (var stream = new FileStream(filePath, FileMode.Create))
        {
            await file.CopyToAsync(stream, ct);
        }

        // Return storageKey - this is what gets stored in LessonAsset.StorageKey
        // and is used by the download token flow (/api/progress/download-token)
        return Ok(new
        {
            storageKey,
            fileName = file.FileName,
            sizeBytes = file.Length,
            note = "Use POST /api/progress/download-token to generate a time-limited download link."
        });
    }

    /// <summary>
    /// Upload a course Scene archive (.zip or .rar only). Max 500MB.
    /// Stored in PRIVATE storage (App_Data/storage/scenes) - NOT under wwwroot.
    /// Access is controlled via authenticated download tokens (/api/progress/courses/{courseId}/scene-download-token).
    /// </summary>
    [HttpPost("scene")]
    [Authorize(Roles = "Instructor,Admin")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(524288000)] // 500 MB
    [EnableRateLimiting("UploadLimiter")]
    public async Task<IActionResult> UploadScene(IFormFile file, CancellationToken ct)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "No file provided." });

        if (file.Length > 500L * 1024 * 1024)
            return BadRequest(new { message = "Scene file size exceeds 500MB limit." });

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedSceneExtensions.Contains(ext))
            return BadRequest(new { message = $"Invalid scene file format '{ext}'. Only .zip and .rar archives are allowed." });

        var basePath = configuration["FileStorage:BasePath"]
            ?? Path.Combine(AppContext.BaseDirectory, "App_Data", "storage");
        Directory.CreateDirectory(basePath);

        var storageKey = $"scenes/{Guid.NewGuid():N}{ext}";
        var filePath = Path.Combine(basePath, storageKey.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

        await using (var stream = new FileStream(filePath, FileMode.Create))
        {
            await file.CopyToAsync(stream, ct);
        }

        return Ok(new
        {
            storageKey,
            fileName = file.FileName,
            sizeBytes = file.Length,
            note = "Pass storageKey, fileName, sizeBytes when creating/updating the course. Students download via POST /api/progress/courses/{courseId}/scene-download-token."
        });
    }
}

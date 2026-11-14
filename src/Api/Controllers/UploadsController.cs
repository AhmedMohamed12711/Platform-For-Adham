using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.IO;

namespace Api.Controllers;

[ApiController]
[Route("api/uploads")]
[Authorize]
public class UploadsController(IWebHostEnvironment env) : ControllerBase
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

    /// <summary>
    /// Upload an image (course thumbnail, user avatar, blog image). Max 5MB.
    /// </summary>
    [HttpPost("image")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> UploadImage(IFormFile file, CancellationToken ct)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "No file provided." });

        if (file.Length > 5 * 1024 * 1024)
            return BadRequest(new { message = "Image size exceeds 5MB limit." });

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedImageExtensions.Contains(ext))
            return BadRequest(new { message = "Invalid image type. Allowed: JPG, PNG, WEBP, GIF." });

        var webRoot = env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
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
    /// Upload course asset/project file (ZIP, RAR, 3D files, PDF). Max 200MB.
    /// </summary>
    [HttpPost("asset")]
    [Authorize(Roles = "Instructor,Admin")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(209715200)] // 200 MB
    public async Task<IActionResult> UploadAsset(IFormFile file, CancellationToken ct)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "No file provided." });

        if (file.Length > 200 * 1024 * 1024)
            return BadRequest(new { message = "File size exceeds 200MB limit." });

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedAssetExtensions.Contains(ext))
            return BadRequest(new { message = $"File format '{ext}' is not supported." });

        var webRoot = env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        var targetDir = Path.Combine(webRoot, "uploads", "assets");
        Directory.CreateDirectory(targetDir);

        var fileName = $"{Guid.NewGuid():N}{ext}";
        var filePath = Path.Combine(targetDir, fileName);

        await using (var stream = new FileStream(filePath, FileMode.Create))
        {
            await file.CopyToAsync(stream, ct);
        }

        var url = $"/uploads/assets/{fileName}";
        return Ok(new
        {
            url,
            storageKey = fileName,
            fileName = file.FileName,
            sizeBytes = file.Length
        });
    }
}

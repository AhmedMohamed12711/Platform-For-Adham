using System.IO.Compression;
using System.Security.Claims;
using Application.Common.Interfaces;
using Infrastructure.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;

namespace Api.Controllers;

[ApiController]
[Route("api/uploads")]
[Authorize(Roles = "Instructor,Admin")]
public class UploadsController(
    IWebHostEnvironment env,
    IConfiguration configuration,
    IFileScanner? fileScanner = null,
    ICacheService? cacheService = null,
    IUploadQuotaService? uploadQuotaService = null) : ControllerBase
{
    private const int MaxZipEntries = 10_000;
    private const long DefaultMaxUncompressedZipBytes = 2L * 1024 * 1024 * 1024; // 2 GB
    private const long DefaultDailyQuotaBytes = 2L * 1024 * 1024 * 1024; // 2 GB/day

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
    /// Upload an image (course thumbnail, scene preview, blog image). Max 5MB.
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

        var quotaError = await CheckQuotaAsync(file.Length, ct);
        if (quotaError != null)
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = quotaError });

        await using var stream = file.OpenReadStream();
        if (!await HasValidMagicBytesAsync(stream, ext, ct))
            return BadRequest(new { message = "File content does not match its declared image format." });

        if (fileScanner != null)
        {
            stream.Position = 0;
            var scan = await fileScanner.ScanAsync(stream, file.FileName, ct);
            if (!scan.IsClean)
                return BadRequest(new { message = $"File rejected by security scanner ({scan.ThreatName ?? "threat detected"})." });
        }

        var webRoot = env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var targetDir = Path.Combine(webRoot, "uploads", "images");
        Directory.CreateDirectory(targetDir);

        var fileName = $"{Guid.NewGuid():N}{ext}";
        var filePath = Path.Combine(targetDir, fileName);

        stream.Position = 0;
        await using (var target = new FileStream(filePath, FileMode.Create))
        {
            await stream.CopyToAsync(target, ct);
        }

        var consumeError = await ConsumeQuotaOrDeleteFileAsync(file.Length, filePath, ct);
        if (consumeError != null)
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = consumeError });

        var url = $"/uploads/images/{fileName}";
        return Ok(new { url, fileName = file.FileName, sizeBytes = file.Length });
    }

    /// <summary>
    /// Upload course asset/project file (ZIP, RAR, 3D files, PDF, MP4). Max 200MB.
    /// Assets are stored in PRIVATE storage (App_Data/storage) - NOT under wwwroot.
    /// Access is controlled via authenticated download tokens (/api/progress/download-token).
    /// </summary>
    [HttpPost("asset")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(209715200)] // 200 MB
    [RequestFormLimits(MultipartBodyLengthLimit = 209715200)]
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

        var quotaError = await CheckQuotaAsync(file.Length, ct);
        if (quotaError != null)
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = quotaError });

        await using var stream = file.OpenReadStream();
        if (!await HasValidMagicBytesAsync(stream, ext, ct))
            return BadRequest(new { message = $"File content does not match its declared '{ext}' format or contains disallowed executable signatures." });

        if (ext == ".zip")
        {
            stream.Position = 0;
            var zipError = ValidateZipArchive(stream);
            if (zipError != null)
                return BadRequest(new { message = zipError });
        }

        if (fileScanner != null)
        {
            stream.Position = 0;
            var scan = await fileScanner.ScanAsync(stream, file.FileName, ct);
            if (!scan.IsClean)
                return BadRequest(new { message = $"File rejected by security scanner ({scan.ThreatName ?? "threat detected"})." });
        }

        var basePath = StoragePaths.ResolveBasePath(configuration);
        Directory.CreateDirectory(basePath);

        var storageKey = $"assets/{Guid.NewGuid():N}{ext}";
        var filePath = Path.Combine(basePath, storageKey.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

        stream.Position = 0;
        await using (var target = new FileStream(filePath, FileMode.Create))
        {
            await stream.CopyToAsync(target, ct);
        }

        var consumeError = await ConsumeQuotaOrDeleteFileAsync(file.Length, filePath, ct);
        if (consumeError != null)
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = consumeError });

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
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(524288000)] // 500 MB
    [RequestFormLimits(MultipartBodyLengthLimit = 524288000)]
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

        var quotaError = await CheckQuotaAsync(file.Length, ct);
        if (quotaError != null)
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = quotaError });

        await using var stream = file.OpenReadStream();
        if (!await HasValidMagicBytesAsync(stream, ext, ct))
            return BadRequest(new { message = $"File content does not match its declared '{ext}' archive format." });

        if (ext == ".zip")
        {
            stream.Position = 0;
            var zipError = ValidateZipArchive(stream);
            if (zipError != null)
                return BadRequest(new { message = zipError });
        }

        if (fileScanner != null)
        {
            stream.Position = 0;
            var scan = await fileScanner.ScanAsync(stream, file.FileName, ct);
            if (!scan.IsClean)
                return BadRequest(new { message = $"File rejected by security scanner ({scan.ThreatName ?? "threat detected"})." });
        }

        var basePath = StoragePaths.ResolveBasePath(configuration);
        Directory.CreateDirectory(basePath);

        var storageKey = $"scenes/{Guid.NewGuid():N}{ext}";
        var filePath = Path.Combine(basePath, storageKey.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

        stream.Position = 0;
        await using (var target = new FileStream(filePath, FileMode.Create))
        {
            await stream.CopyToAsync(target, ct);
        }

        var consumeError = await ConsumeQuotaOrDeleteFileAsync(file.Length, filePath, ct);
        if (consumeError != null)
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = consumeError });

        return Ok(new
        {
            storageKey,
            fileName = file.FileName,
            sizeBytes = file.Length,
            note = "Pass storageKey, fileName, sizeBytes when creating/updating the course. Students download via POST /api/progress/courses/{courseId}/scene-download-token."
        });
    }

    private async Task<string?> CheckQuotaAsync(long bytes, CancellationToken ct)
    {
        var userIdRaw = User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userIdRaw))
            return null;

        var quotaLimit = configuration.GetValue<long?>("Uploads:DailyQuotaBytes") ?? DefaultDailyQuotaBytes;
        if (quotaLimit <= 0)
            return null;

        if (uploadQuotaService != null && Guid.TryParse(userIdRaw, out var userId))
            return await uploadQuotaService.CheckRemainingAsync(userId, bytes, quotaLimit, ct);

        if (cacheService != null)
        {
            var key = $"v1:upload-quota:{userIdRaw}:{DateTime.UtcNow:yyyyMMdd}";
            var current = await cacheService.GetAsync<long?>(key, ct) ?? 0L;
            if (current + bytes > quotaLimit)
                return $"Daily upload quota ({quotaLimit / (1024 * 1024)} MB) exceeded.";
        }

        return null;
    }

    private async Task<string?> ConsumeQuotaOrDeleteFileAsync(long bytes, string savedFilePath, CancellationToken ct)
    {
        var userIdRaw = User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userIdRaw))
            return null;

        var quotaLimit = configuration.GetValue<long?>("Uploads:DailyQuotaBytes") ?? DefaultDailyQuotaBytes;
        if (quotaLimit <= 0)
            return null;

        string? error = null;
        if (uploadQuotaService != null && Guid.TryParse(userIdRaw, out var userId))
        {
            error = await uploadQuotaService.TryConsumeAsync(userId, bytes, quotaLimit, ct);
        }
        else if (cacheService != null)
        {
            var key = $"v1:upload-quota:{userIdRaw}:{DateTime.UtcNow:yyyyMMdd}";
            var current = await cacheService.GetAsync<long?>(key, ct) ?? 0L;
            if (current + bytes > quotaLimit)
                error = $"Daily upload quota ({quotaLimit / (1024 * 1024)} MB) exceeded.";
            else
                await cacheService.SetAsync(key, current + bytes, TimeSpan.FromDays(1), ct);
        }

        if (error != null && System.IO.File.Exists(savedFilePath))
        {
            try { System.IO.File.Delete(savedFilePath); } catch { /* best-effort cleanup */ }
        }

        return error;
    }

    private static async Task<bool> HasValidMagicBytesAsync(Stream stream, string ext, CancellationToken ct)
    {
        var buffer = new byte[16];
        stream.Position = 0;
        var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
        stream.Position = 0;

        if (read < 2)
            return false;

        // Reject Windows PE executables (MZ), ELF binaries, and shell shebangs regardless of extension
        if ((buffer[0] == 0x4D && buffer[1] == 0x5A) || // MZ
            (read >= 4 && buffer[0] == 0x7F && buffer[1] == 0x45 && buffer[2] == 0x4C && buffer[3] == 0x46) || // \x7FELF
            (buffer[0] == 0x23 && buffer[1] == 0x21)) // #!
        {
            return false;
        }

        return ext switch
        {
            ".jpg" or ".jpeg" => read >= 3 && buffer[0] == 0xFF && buffer[1] == 0xD8 && buffer[2] == 0xFF,
            ".png" => read >= 8 && buffer[0] == 0x89 && buffer[1] == 0x50 && buffer[2] == 0x4E && buffer[3] == 0x47
                              && buffer[4] == 0x0D && buffer[5] == 0x0A && buffer[6] == 0x1A && buffer[7] == 0x0A,
            ".gif" => read >= 4 && buffer[0] == 0x47 && buffer[1] == 0x49 && buffer[2] == 0x46 && buffer[3] == 0x38,
            ".webp" => read >= 12 && buffer[0] == 0x52 && buffer[1] == 0x49 && buffer[2] == 0x46 && buffer[3] == 0x46
                                  && buffer[8] == 0x57 && buffer[9] == 0x45 && buffer[10] == 0x42 && buffer[11] == 0x50,
            ".zip" => read >= 4 && buffer[0] == 0x50 && buffer[1] == 0x4B
                              && ((buffer[2] == 0x03 && buffer[3] == 0x04)
                               || (buffer[2] == 0x05 && buffer[3] == 0x06)
                               || (buffer[2] == 0x07 && buffer[3] == 0x08)),
            ".rar" => read >= 6 && buffer[0] == 0x52 && buffer[1] == 0x61 && buffer[2] == 0x72
                              && buffer[3] == 0x21 && buffer[4] == 0x1A && buffer[5] == 0x07,
            ".7z" => read >= 6 && buffer[0] == 0x37 && buffer[1] == 0x7A && buffer[2] == 0xBC
                             && buffer[3] == 0xAF && buffer[4] == 0x27 && buffer[5] == 0x1C,
            ".pdf" => read >= 4 && buffer[0] == 0x25 && buffer[1] == 0x50 && buffer[2] == 0x44 && buffer[3] == 0x46,
            ".mp4" => read >= 8 && buffer[4] == 0x66 && buffer[5] == 0x74 && buffer[6] == 0x79 && buffer[7] == 0x70,
            // 3D project files (.blend, .max, .fbx, .obj, .c4d, .psd, .txt): verified not executable above
            _ => true
        };
    }

    private string? ValidateZipArchive(Stream stream)
    {
        var maxUncompressed = configuration.GetValue<long?>("Uploads:MaxUncompressedZipBytes")
            ?? DefaultMaxUncompressedZipBytes;

        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

            if (archive.Entries.Count > MaxZipEntries)
                return $"ZIP archive contains too many entries ({archive.Entries.Count} > {MaxZipEntries}).";

            long totalUncompressed = 0;
            foreach (var entry in archive.Entries)
            {
                var fullName = entry.FullName;
                if (string.IsNullOrEmpty(fullName))
                    continue;

                if (fullName.Contains("..", StringComparison.Ordinal) ||
                    fullName.StartsWith('/') ||
                    fullName.StartsWith('\\') ||
                    Path.IsPathRooted(fullName) ||
                    fullName.Contains(':'))
                {
                    return $"ZIP archive contains unsafe entry path '{fullName}'.";
                }

                totalUncompressed += entry.Length;
                if (totalUncompressed > maxUncompressed)
                    return $"ZIP uncompressed size exceeds allowed limit ({maxUncompressed / (1024 * 1024)} MB).";
            }

            return null;
        }
        catch (InvalidDataException)
        {
            return "Corrupted or invalid ZIP archive.";
        }
    }
}

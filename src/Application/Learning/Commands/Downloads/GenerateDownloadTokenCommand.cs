using Application.Common.Interfaces;
using Domain.Learning;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Learning.Commands.Downloads;

public record GenerateDownloadTokenCommand(
    Guid UserId,
    Guid CourseOrItemId,
    Guid LessonId,
    Guid AssetId) : IRequest<DownloadTokenResultDto>;

public record GenerateCourseSceneDownloadTokenCommand(
    Guid UserId,
    Guid CourseId,
    bool IsAdmin = false) : IRequest<DownloadTokenResultDto>;

public record DownloadTokenResultDto(
    Guid Token,
    string ResourceKey,
    string FileName,
    DateTime ExpiresAt,
    string DownloadUrl);

public record ValidateDownloadTokenQuery(Guid TokenId) : IRequest<DownloadTokenValidationResultDto>;

public record DownloadTokenValidationResultDto(
    bool IsValid,
    string? StorageKey,
    string? FileName,
    string? SignedUrl);

public class DownloadTokenCommandHandler(
    ILearningDbContext learningDb,
    IPaymentsDbContext paymentsDb,
    ICatalogDbContext catalogDb,
    IDownloadTokenCache tokenCache,
    IFileStorage fileStorage)
    : IRequestHandler<GenerateDownloadTokenCommand, DownloadTokenResultDto>,
      IRequestHandler<GenerateCourseSceneDownloadTokenCommand, DownloadTokenResultDto>,
      IRequestHandler<ValidateDownloadTokenQuery, DownloadTokenValidationResultDto>
{
    public async Task<DownloadTokenResultDto> Handle(GenerateDownloadTokenCommand request, CancellationToken cancellationToken)
    {
        // 1. Verify entitlement: User must either be actively enrolled in the course
        //    OR have a paid order for the item (SQL-translatable checks only)
        var now = DateTime.UtcNow;
        var isEnrolled = await learningDb.Enrollments
            .AsNoTracking()
            .AnyAsync(e => e.StudentId == request.UserId
                        && e.CourseId == request.CourseOrItemId
                        && !e.IsRevoked
                        && (e.ExpiresAt == null || e.ExpiresAt > now), cancellationToken);

        var hasPaidOrder = false;
        if (!isEnrolled)
        {
            hasPaidOrder = await paymentsDb.Orders
                .AsNoTracking()
                .AnyAsync(o => o.UserId == request.UserId
                            && o.Status == Domain.Payments.OrderStatus.Paid
                            && o.Items.Any(i => i.CourseId == request.CourseOrItemId), cancellationToken);
        }

        if (!isEnrolled && !hasPaidOrder)
        {
            throw new UnauthorizedAccessException("Download access denied: User does not own this item or course.");
        }

        // 2. SECURITY: resolve the asset server-side from the Catalog.
        //    The asset must belong to the requested lesson, and the lesson must
        //    belong to the requested course — a client-supplied storage key would
        //    let a student read arbitrary files from storage.
        var asset = await catalogDb.LessonAssets
            .AsNoTracking()
            .Where(a => a.Id == request.AssetId
                     && a.LessonId == request.LessonId
                     && a.Lesson.Section.CourseId == request.CourseOrItemId
                     && a.AllowedDownload)
            .Select(a => new { a.StorageKey, a.FileName })
            .FirstOrDefaultAsync(cancellationToken);

        if (asset == null)
        {
            throw new KeyNotFoundException("Asset not found for this lesson, or downloads are not allowed for it.");
        }

        // 3. Generate token with 15-minute expiration
        var token = new DownloadToken
        {
            Token = Guid.NewGuid(),
            UserId = request.UserId,
            LessonId = request.LessonId,
            StorageKey = asset.StorageKey,
            FileName = asset.FileName,
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };

        await tokenCache.StoreAsync(token, cancellationToken);

        var downloadUrl = $"/api/progress/download/{token.Token}";

        return new DownloadTokenResultDto(
            token.Token,
            token.StorageKey,
            token.FileName,
            token.ExpiresAt,
            downloadUrl
        );
    }

    public async Task<DownloadTokenResultDto> Handle(GenerateCourseSceneDownloadTokenCommand request, CancellationToken cancellationToken)
    {
        var course = await catalogDb.Courses
            .AsNoTracking()
            .Where(c => c.Id == request.CourseId)
            .Select(c => new { c.Id, c.InstructorId, c.SceneFileStorageKey, c.SceneFileName })
            .FirstOrDefaultAsync(cancellationToken);

        if (course == null || string.IsNullOrWhiteSpace(course.SceneFileStorageKey))
        {
            throw new KeyNotFoundException("Scene file not found for this course.");
        }

        var isAuthorized = request.IsAdmin || course.InstructorId == request.UserId;
        if (!isAuthorized)
        {
            var now = DateTime.UtcNow;
            var isEnrolled = await learningDb.Enrollments
                .AsNoTracking()
                .AnyAsync(e => e.StudentId == request.UserId
                            && e.CourseId == request.CourseId
                            && !e.IsRevoked
                            && (e.ExpiresAt == null || e.ExpiresAt > now), cancellationToken);

            var hasPaidOrder = isEnrolled || await paymentsDb.Orders
                .AsNoTracking()
                .AnyAsync(o => o.UserId == request.UserId
                            && o.Status == Domain.Payments.OrderStatus.Paid
                            && o.Items.Any(i => i.CourseId == request.CourseId), cancellationToken);

            isAuthorized = isEnrolled || hasPaidOrder;
        }

        if (!isAuthorized)
        {
            throw new UnauthorizedAccessException("Download access denied: User does not own this course.");
        }

        var fileName = !string.IsNullOrWhiteSpace(course.SceneFileName)
            ? course.SceneFileName
            : Path.GetFileName(course.SceneFileStorageKey);

        var token = new DownloadToken
        {
            Token = Guid.NewGuid(),
            UserId = request.UserId,
            LessonId = course.Id,
            StorageKey = course.SceneFileStorageKey,
            FileName = fileName,
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };

        await tokenCache.StoreAsync(token, cancellationToken);

        return new DownloadTokenResultDto(
            token.Token,
            token.StorageKey,
            token.FileName,
            token.ExpiresAt,
            $"/api/progress/download/{token.Token}"
        );
    }

    public async Task<DownloadTokenValidationResultDto> Handle(ValidateDownloadTokenQuery request, CancellationToken cancellationToken)
    {
        var token = await tokenCache.ConsumeAsync(request.TokenId, cancellationToken);
        if (token == null)
        {
            return new DownloadTokenValidationResultDto(false, null, null, null);
        }

        // Generate signed S3 / CDN URL for download
        var expiry = TimeSpan.FromMinutes(30);
        var signedUrl = await fileStorage.GetSignedUrlAsync(token.StorageKey, expiry, cancellationToken);

        return new DownloadTokenValidationResultDto(
            IsValid: true,
            StorageKey: token.StorageKey,
            FileName: token.FileName,
            SignedUrl: signedUrl
        );
    }
}

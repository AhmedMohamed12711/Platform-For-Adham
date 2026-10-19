using Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Learning.Queries.Playback;

public record GetLessonPlaybackUrlQuery(
    Guid StudentId,
    Guid CourseId,
    Guid LessonId) : IRequest<PlaybackUrlDto>;

public record PlaybackUrlDto(
    Guid LessonId,
    string StorageKey,
    string PlaybackUrl,
    DateTime ExpiresAt);

public class GetLessonPlaybackUrlQueryHandler(
    ILearningDbContext learningDb,
    ICatalogDbContext catalogDb,
    IFileStorage fileStorage) : IRequestHandler<GetLessonPlaybackUrlQuery, PlaybackUrlDto>
{
    public async Task<PlaybackUrlDto> Handle(GetLessonPlaybackUrlQuery request, CancellationToken cancellationToken)
    {
        // 1. Verify student has an ACTIVE enrollment (not revoked, not expired).
        //    Written as translatable SQL — do NOT use the computed IsActive property here.
        var now = DateTime.UtcNow;
        var isEnrolled = await learningDb.Enrollments
            .AsNoTracking()
            .AnyAsync(e => e.StudentId == request.StudentId
                        && e.CourseId == request.CourseId
                        && !e.IsRevoked
                        && (e.ExpiresAt == null || e.ExpiresAt > now), cancellationToken);

        if (!isEnrolled)
        {
            throw new UnauthorizedAccessException("Playback denied: Student is not actively enrolled in this course.");
        }

        // 2. SECURITY: resolve the StorageKey from the Catalog lesson itself.
        //    Never trust a client-supplied storage key — the lesson must belong
        //    to the requested course, otherwise a student enrolled in a cheap
        //    course could stream any file in storage.
        var lesson = await catalogDb.Lessons
            .AsNoTracking()
            .Where(l => l.Id == request.LessonId
                     && l.Section.CourseId == request.CourseId
                     && l.Section.Course.Status == Domain.Catalog.CourseStatus.Published)
            .Select(l => new { l.VideoUrl })
            .FirstOrDefaultAsync(cancellationToken);

        if (lesson == null || string.IsNullOrEmpty(lesson.VideoUrl))
        {
            throw new KeyNotFoundException("Lesson not found in this course or it has no video.");
        }

        // 3. Generate signed playback URL (valid for 4 hours)
        var expiry = TimeSpan.FromHours(4);
        var signedUrl = await fileStorage.GetSignedUrlAsync(lesson.VideoUrl, expiry, cancellationToken);

        return new PlaybackUrlDto(
            request.LessonId,
            lesson.VideoUrl,
            signedUrl,
            DateTime.UtcNow.Add(expiry)
        );
    }
}

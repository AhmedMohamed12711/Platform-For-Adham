using Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Queries.PreviewLesson;

/// <summary>
/// Returns a signed streaming URL for a preview lesson — no authentication required.
/// Only works for lessons marked IsPreview = true.
/// </summary>
public record GetPreviewLessonQuery(string CourseSlug, Guid LessonId) : IRequest<PreviewLessonDto?>;

public record PreviewLessonDto(
    Guid LessonId,
    string Title,
    string? VideoUrl,
    int DurationMinutes,
    string? ContentText);

public class GetPreviewLessonQueryHandler(ICatalogDbContext catalogDb, IFileStorage fileStorage)
    : IRequestHandler<GetPreviewLessonQuery, PreviewLessonDto?>
{
    public async Task<PreviewLessonDto?> Handle(GetPreviewLessonQuery request, CancellationToken cancellationToken)
    {
        var course = await catalogDb.Courses
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Slug == request.CourseSlug, cancellationToken);

        if (course == null) return null;

        var lesson = await catalogDb.Lessons
            .AsNoTracking()
            .Include(l => l.Section)
            .FirstOrDefaultAsync(l => l.Id == request.LessonId && l.Section.CourseId == course.Id, cancellationToken);

        if (lesson == null || !lesson.IsPreview) return null;

        // Generate a signed URL for preview playback
        string? signedUrl = null;
        if (!string.IsNullOrEmpty(lesson.VideoUrl))
        {
            signedUrl = await fileStorage.GetSignedUrlAsync(lesson.VideoUrl, TimeSpan.FromMinutes(30), cancellationToken);
        }

        return new PreviewLessonDto(
            lesson.Id,
            lesson.Title,
            signedUrl,
            lesson.DurationMinutes,
            lesson.ContentText
        );
    }
}

using Application.Catalog.DTOs;
using Application.Common.Interfaces;
using Domain.Catalog;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Queries.GetCourseBySlug;

public record GetCourseBySlugQuery(string Slug) : IRequest<CourseDetailsDto?>;

public class GetCourseBySlugQueryHandler(ICatalogDbContext dbContext, ICacheService? cache = null)
    : IRequestHandler<GetCourseBySlugQuery, CourseDetailsDto?>
{
    public async Task<CourseDetailsDto?> Handle(GetCourseBySlugQuery request, CancellationToken cancellationToken)
    {
        var cacheKey = CacheKeys.CourseBySlug(request.Slug);
        if (cache is not null)
        {
            var cached = await cache.GetAsync<CourseDetailsDto>(cacheKey, cancellationToken);
            if (cached is not null)
                return cached;
        }

        var course = await dbContext.Courses
            .AsNoTracking()
            .AsSplitQuery()
            .Include(c => c.Category)
            .Include(c => c.SoftwareTags).ThenInclude(st => st.SoftwareTag)
            .Include(c => c.Sections.OrderBy(s => s.Order)).ThenInclude(s => s.Lessons.OrderBy(l => l.Order)).ThenInclude(l => l.Assets)
            .Include(c => c.Reviews.Where(r => r.ModerationStatus == ReviewModerationStatus.Approved))
            .FirstOrDefaultAsync(c => c.Slug == request.Slug, cancellationToken);

        if (course == null) return null;

        var softwareTags = course.SoftwareTags
            .Select(st => new SoftwareTagDto(st.SoftwareTag.Id, st.SoftwareTag.Name, st.SoftwareTag.Slug, st.SoftwareTag.IconUrl))
            .ToList();

        var sections = course.Sections
            .Select(s => new SectionDto(
                s.Id,
                s.CourseId,
                s.Title,
                s.Order,
                s.Lessons.Select(l => new LessonDto(
                    l.Id,
                    l.SectionId,
                    l.Title,
                    l.IsPreview ? l.VideoUrl : null, // Hide non-preview video URLs for visitors
                    l.DurationMinutes,
                    l.IsPreview,
                    l.Order,
                    l.Type,
                    l.IsPreview ? l.ContentText : null,
                    l.Assets.Select(a => new LessonAssetDto(a.Id, a.FileName, a.SizeBytes, a.AllowedDownload)).ToList()
                )).ToList()
            )).ToList();

        var reviews = course.Reviews
            .Select(r => new ReviewDto(r.Id, r.CourseId, r.StudentId, r.StudentName, r.Rating, r.Comment, r.CreatedAt))
            .ToList();

        var dto = new CourseDetailsDto(
            course.Id,
            course.Title,
            course.Slug,
            course.Subtitle,
            course.Description,
            course.InstructorId,
            course.InstructorName,
            course.CategoryId,
            course.Category.Name,
            course.Level,
            course.Price,
            course.DiscountPrice,
            course.Status,
            course.DurationMinutes,
            course.IsLifetimeAccess,
            course.ThumbnailUrl,
            course.PreviewVideoUrl,
            course.SceneImageUrl,
            course.SceneFileName,
            course.SceneFileSizeBytes,
            !string.IsNullOrWhiteSpace(course.SceneFileStorageKey),
            course.AverageRating,
            course.TotalReviews,
            course.EnrolledStudentsCount,
            softwareTags,
            sections,
            reviews
        );

        if (cache is not null && course.Status == CourseStatus.Published)
        {
            await cache.SetAsync(cacheKey, dto, TimeSpan.FromMinutes(2), cancellationToken);
        }

        return dto;
    }
}

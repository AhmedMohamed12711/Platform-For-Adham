using Application.Catalog.DTOs;
using Application.Common.Interfaces;
using Domain.Catalog;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Queries.GetPublishedCourses;

public record PagedResult<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize);

public record GetPublishedCoursesQuery(
    string? Search = null,
    Guid? CategoryId = null,
    CourseLevel? Level = null,
    Guid? SoftwareTagId = null,
    decimal? MaxPrice = null,
    double? MinRating = null,
    int Page = 1,
    int PageSize = 10,
    string? SortBy = null
) : IRequest<PagedResult<CourseSummaryDto>>;

public class GetPublishedCoursesQueryHandler(ICatalogDbContext dbContext)
    : IRequestHandler<GetPublishedCoursesQuery, PagedResult<CourseSummaryDto>>
{
    public async Task<PagedResult<CourseSummaryDto>> Handle(GetPublishedCoursesQuery request, CancellationToken cancellationToken)
    {
        var query = dbContext.Courses
            .AsNoTracking()
            .Where(c => c.Status == CourseStatus.Published);

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.Trim().ToLower();
            query = query.Where(c => c.Title.ToLower().Contains(search) || c.Subtitle.ToLower().Contains(search) || c.Description.ToLower().Contains(search));
        }

        if (request.CategoryId.HasValue)
        {
            query = query.Where(c => c.CategoryId == request.CategoryId.Value);
        }

        if (request.Level.HasValue && request.Level != CourseLevel.AllLevels)
        {
            query = query.Where(c => c.Level == request.Level.Value);
        }

        if (request.SoftwareTagId.HasValue)
        {
            query = query.Where(c => c.SoftwareTags.Any(st => st.SoftwareTagId == request.SoftwareTagId.Value));
        }

        if (request.MaxPrice.HasValue)
        {
            query = query.Where(c => (c.DiscountPrice ?? c.Price) <= request.MaxPrice.Value);
        }

        if (request.MinRating.HasValue)
        {
            query = query.Where(c => c.AverageRating >= request.MinRating.Value);
        }

        query = request.SortBy?.ToLower() switch
        {
            "price_asc" => query.OrderBy(c => c.DiscountPrice ?? c.Price),
            "price_desc" => query.OrderByDescending(c => c.DiscountPrice ?? c.Price),
            "rating" => query.OrderByDescending(c => c.AverageRating),
            "popular" => query.OrderByDescending(c => c.EnrolledStudentsCount),
            _ => query.OrderByDescending(c => c.CreatedAt)
        };

        var totalCount = await query.CountAsync(cancellationToken);

        var page = request.Page < 1 ? 1 : request.Page;
        var pageSize = request.PageSize is < 1 or > 100 ? 10 : request.PageSize;

        var items = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => new CourseSummaryDto(
                c.Id,
                c.Title,
                c.Slug,
                c.Subtitle,
                c.InstructorId,
                c.InstructorName,
                c.CategoryId,
                c.Category.Name,
                c.Level,
                c.Price,
                c.DiscountPrice,
                c.Status,
                c.DurationMinutes,
                c.ThumbnailUrl,
                c.SceneImageUrl,
                !string.IsNullOrWhiteSpace(c.SceneFileStorageKey),
                c.AverageRating,
                c.TotalReviews,
                c.EnrolledStudentsCount,
                c.SoftwareTags.Select(st => new SoftwareTagDto(st.SoftwareTag.Id, st.SoftwareTag.Name, st.SoftwareTag.Slug, st.SoftwareTag.IconUrl)).ToList()
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<CourseSummaryDto>(items, totalCount, page, pageSize);
    }
}

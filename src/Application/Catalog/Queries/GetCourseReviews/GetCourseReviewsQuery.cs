using Application.Catalog.DTOs;
using Application.Common.Interfaces;
using Application.Catalog.Queries.GetPublishedCourses;
using Domain.Catalog;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Queries.GetCourseReviews;

public record GetCourseReviewsQuery(
    Guid CourseId,
    int Page = 1,
    int PageSize = 10
) : IRequest<PagedResult<ReviewDto>>;

public class GetCourseReviewsQueryHandler(ICatalogDbContext dbContext)
    : IRequestHandler<GetCourseReviewsQuery, PagedResult<ReviewDto>>
{
    public async Task<PagedResult<ReviewDto>> Handle(GetCourseReviewsQuery request, CancellationToken cancellationToken)
    {
        var query = dbContext.Reviews
            .AsNoTracking()
            .Where(r => r.CourseId == request.CourseId && r.ModerationStatus == ReviewModerationStatus.Approved)
            .OrderByDescending(r => r.CreatedAt);

        var totalCount = await query.CountAsync(cancellationToken);

        var page = request.Page < 1 ? 1 : request.Page;
        var pageSize = request.PageSize is < 1 or > 50 ? 10 : request.PageSize;

        var items = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new ReviewDto(
                r.Id, r.CourseId, r.StudentId, r.StudentName,
                r.Rating, r.Comment, r.CreatedAt))
            .ToListAsync(cancellationToken);

        return new PagedResult<ReviewDto>(items, totalCount, page, pageSize);
    }
}

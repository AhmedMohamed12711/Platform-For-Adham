using Application.Catalog.DTOs;
using Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Queries.GetInstructorCourses;

public record GetInstructorCoursesQuery(Guid InstructorId) : IRequest<IReadOnlyList<CourseSummaryDto>>;

public class GetInstructorCoursesQueryHandler(ICatalogDbContext dbContext)
    : IRequestHandler<GetInstructorCoursesQuery, IReadOnlyList<CourseSummaryDto>>
{
    public async Task<IReadOnlyList<CourseSummaryDto>> Handle(GetInstructorCoursesQuery request, CancellationToken cancellationToken)
    {
        return await dbContext.Courses
            .AsNoTracking()
            .Where(c => c.InstructorId == request.InstructorId)
            .OrderByDescending(c => c.CreatedAt)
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
    }
}

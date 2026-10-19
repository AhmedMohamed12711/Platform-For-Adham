using Application.Common.Interfaces;
using Domain.Catalog;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Admin.Queries;

public record GetPendingCoursesQuery : IRequest<List<PendingCourseDto>>;

public record PendingCourseDto(
    Guid CourseId,
    string Title,
    string InstructorName,
    string CategoryName,
    decimal Price,
    CourseStatus Status,
    DateTime CreatedAt);

public class GetPendingCoursesQueryHandler(ICatalogDbContext catalogDb)
    : IRequestHandler<GetPendingCoursesQuery, List<PendingCourseDto>>
{
    public async Task<List<PendingCourseDto>> Handle(GetPendingCoursesQuery request, CancellationToken cancellationToken)
    {
        var courses = await catalogDb.Courses
            .AsNoTracking()
            .Include(c => c.Category)
            .Where(c => c.Status != CourseStatus.Published)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new PendingCourseDto(
                c.Id,
                c.Title,
                c.InstructorName,
                c.Category != null ? c.Category.Name : "Uncategorized",
                c.Price,
                c.Status,
                c.CreatedAt
            ))
            .ToListAsync(cancellationToken);

        return courses;
    }
}

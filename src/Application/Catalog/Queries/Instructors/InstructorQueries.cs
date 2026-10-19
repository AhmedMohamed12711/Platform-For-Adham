using Application.Common.Interfaces;
using Domain.Catalog;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Queries.Instructors;

// ─── List Instructors ─────────────────────────────────────────────────────────

public record GetInstructorsQuery : IRequest<IReadOnlyList<InstructorSummaryDto>>;

public record InstructorSummaryDto(
    Guid Id,
    string FullName,
    string? AvatarUrl,
    string? Bio,
    int CoursesCount,
    double AverageRating);

public class GetInstructorsQueryHandler(
    IIdentityDbContext identityDb,
    ICatalogDbContext catalogDb)
    : IRequestHandler<GetInstructorsQuery, IReadOnlyList<InstructorSummaryDto>>
{
    public async Task<IReadOnlyList<InstructorSummaryDto>> Handle(GetInstructorsQuery request, CancellationToken cancellationToken)
    {
        // Get all distinct instructor IDs from published courses
        var instructorIds = await catalogDb.Courses
            .AsNoTracking()
            .Where(c => c.Status == CourseStatus.Published)
            .Select(c => c.InstructorId)
            .Distinct()
            .ToListAsync(cancellationToken);

        if (instructorIds.Count == 0)
            return [];

        var users = await identityDb.Users
            .AsNoTracking()
            .Where(u => instructorIds.Contains(u.Id))
            .ToListAsync(cancellationToken);

        var result = new List<InstructorSummaryDto>();

        foreach (var user in users)
        {
            var courses = await catalogDb.Courses
                .AsNoTracking()
                .Where(c => c.InstructorId == user.Id && c.Status == CourseStatus.Published)
                .ToListAsync(cancellationToken);

            var coursesCount = courses.Count;
            var avgRating = courses.Count != 0 ? Math.Round(courses.Average(c => c.AverageRating), 1) : 0;

            result.Add(new InstructorSummaryDto(
                user.Id,
                user.FullName,
                user.AvatarUrl,
                user.Bio,
                coursesCount,
                avgRating
            ));
        }

        return result;
    }
}

// ─── Get Instructor Profile ───────────────────────────────────────────────────

public record GetInstructorProfileQuery(Guid InstructorId) : IRequest<InstructorProfileDto?>;

public record InstructorProfileDto(
    Guid Id,
    string FullName,
    string? AvatarUrl,
    string? Bio,
    int CoursesCount,
    int TotalStudents,
    double AverageRating,
    IReadOnlyList<InstructorCourseCardDto> Courses);

public record InstructorCourseCardDto(
    Guid Id,
    string Title,
    string Slug,
    string CategoryName,
    decimal Price,
    decimal? DiscountPrice,
    double AverageRating,
    int TotalReviews,
    int EnrolledStudentsCount,
    string? ThumbnailUrl);

public class GetInstructorProfileQueryHandler(
    IIdentityDbContext identityDb,
    ICatalogDbContext catalogDb)
    : IRequestHandler<GetInstructorProfileQuery, InstructorProfileDto?>
{
    public async Task<InstructorProfileDto?> Handle(GetInstructorProfileQuery request, CancellationToken cancellationToken)
    {
        var user = await identityDb.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == request.InstructorId, cancellationToken);

        if (user == null) return null;

        var courses = await catalogDb.Courses
            .AsNoTracking()
            .Include(c => c.Category)
            .Where(c => c.InstructorId == request.InstructorId && c.Status == CourseStatus.Published)
            .ToListAsync(cancellationToken);

        var courseCards = courses.Select(c => new InstructorCourseCardDto(
            c.Id, c.Title, c.Slug,
            c.Category?.Name ?? "3D",
            c.Price, c.DiscountPrice,
            c.AverageRating, c.TotalReviews, c.EnrolledStudentsCount,
            c.ThumbnailUrl
        )).ToList();

        return new InstructorProfileDto(
            user.Id,
            user.FullName,
            user.AvatarUrl,
            user.Bio,
            courses.Count,
            courses.Sum(c => c.EnrolledStudentsCount),
            courses.Count != 0 ? Math.Round(courses.Average(c => c.AverageRating), 1) : 0,
            courseCards
        );
    }
}

using Application.Common.Interfaces;
using Domain.Catalog;
using Domain.Payments;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Queries.InstructorDashboard;

public record GetInstructorDashboardQuery(Guid InstructorId) : IRequest<InstructorDashboardDto>;

public record InstructorDashboardDto(
    int TotalCourses,
    int PublishedCourses,
    int TotalStudents,
    decimal TotalRevenue,
    double AverageRating,
    int TotalReviews,
    IReadOnlyList<InstructorCourseStatsDto> CourseStats,
    IReadOnlyList<RecentReviewDto> RecentReviews);

public record InstructorCourseStatsDto(
    Guid CourseId,
    string Title,
    string Slug,
    CourseStatus Status,
    int EnrolledStudents,
    double AverageRating,
    int TotalReviews,
    decimal Revenue,
    DateTime CreatedAt);

public record RecentReviewDto(
    Guid ReviewId,
    string CourseTitle,
    string StudentName,
    int Rating,
    string? Comment,
    DateTime CreatedAt);

public class GetInstructorDashboardQueryHandler(
    ICatalogDbContext catalogDb,
    IPaymentsDbContext paymentsDb)
    : IRequestHandler<GetInstructorDashboardQuery, InstructorDashboardDto>
{
    public async Task<InstructorDashboardDto> Handle(GetInstructorDashboardQuery request, CancellationToken cancellationToken)
    {
        // Get instructor's courses
        var courses = await catalogDb.Courses
            .AsNoTracking()
            .Where(c => c.InstructorId == request.InstructorId)
            .ToListAsync(cancellationToken);

        var courseIds = courses.Select(c => c.Id).ToList();

        // Revenue from paid orders
        var revenue = await paymentsDb.OrderItems
            .AsNoTracking()
            .Where(i => courseIds.Contains(i.CourseId) && i.Order.Status == OrderStatus.Paid)
            .SumAsync(i => i.UnitPrice, cancellationToken);

        // Recent reviews
        var recentReviews = await catalogDb.Reviews
            .AsNoTracking()
            .Include(r => r.Course)
            .Where(r => courseIds.Contains(r.CourseId))
            .OrderByDescending(r => r.CreatedAt)
            .Take(10)
            .Select(r => new RecentReviewDto(
                r.Id, r.Course.Title, r.StudentName,
                r.Rating, r.Comment, r.CreatedAt))
            .ToListAsync(cancellationToken);

        // Course-level stats
        var courseStats = courses.Select(c => new InstructorCourseStatsDto(
            c.Id, c.Title, c.Slug, c.Status,
            c.EnrolledStudentsCount, c.AverageRating,
            c.TotalReviews, 0, c.CreatedAt
        )).ToList();

        // Enrich with revenue per course
        var revenuePerCourse = await paymentsDb.OrderItems
            .AsNoTracking()
            .Where(i => courseIds.Contains(i.CourseId) && i.Order.Status == OrderStatus.Paid)
            .GroupBy(i => i.CourseId)
            .Select(g => new { CourseId = g.Key, Revenue = g.Sum(x => x.UnitPrice) })
            .ToDictionaryAsync(x => x.CourseId, x => x.Revenue, cancellationToken);

        var enrichedStats = courseStats.Select(cs =>
            cs with { Revenue = revenuePerCourse.GetValueOrDefault(cs.CourseId, 0) }
        ).ToList();

        return new InstructorDashboardDto(
            TotalCourses: courses.Count,
            PublishedCourses: courses.Count(c => c.Status == CourseStatus.Published),
            TotalStudents: courses.Sum(c => c.EnrolledStudentsCount),
            TotalRevenue: revenue,
            AverageRating: courses.Any() ? Math.Round(courses.Average(c => c.AverageRating), 2) : 0,
            TotalReviews: courses.Sum(c => c.TotalReviews),
            CourseStats: enrichedStats,
            RecentReviews: recentReviews
        );
    }
}

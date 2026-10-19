using Application.Common.Interfaces;
using Domain.Catalog;
using Domain.Payments;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Admin.Queries;

public record GetAdminStatisticsQuery : IRequest<AdminStatisticsDto>;

public record AdminStatisticsDto(
    decimal TotalRevenue,
    int TotalPaidOrders,
    int TotalRegisteredUsers,
    int TotalPublishedCourses,
    int TotalPendingCourses,
    int TotalActiveEnrollments,
    List<TopSellingCourseDto> TopSellingCourses);

public record TopSellingCourseDto(
    Guid CourseId,
    string CourseTitle,
    string InstructorName,
    decimal Price,
    int SalesCount,
    decimal TotalRevenue);

public class GetAdminStatisticsQueryHandler(
    IPaymentsDbContext paymentsDb,
    ICatalogDbContext catalogDb,
    ILearningDbContext learningDb,
    IIdentityDbContext identityDb)
    : IRequestHandler<GetAdminStatisticsQuery, AdminStatisticsDto>
{
    public async Task<AdminStatisticsDto> Handle(GetAdminStatisticsQuery request, CancellationToken cancellationToken)
    {
        // 1. Calculate revenue and order counts
        var paidOrders = await paymentsDb.Orders
            .AsNoTracking()
            .Where(o => o.Status == OrderStatus.Paid)
            .ToListAsync(cancellationToken);

        decimal totalRevenue = paidOrders.Sum(o => o.TotalAfterCoupon);
        int totalPaidOrders = paidOrders.Count;

        // 2. Count registered users
        int totalUsers = await identityDb.Users.CountAsync(cancellationToken);

        // 3. Count courses status
        var courses = await catalogDb.Courses
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        int publishedCourses = courses.Count(c => c.Status == CourseStatus.Published);
        int pendingCourses = courses.Count(c => c.Status == CourseStatus.Draft || c.Status == CourseStatus.Archived);

        // 4. Enrollments count
        int activeEnrollments = await learningDb.Enrollments.CountAsync(cancellationToken);

        // 5. Top selling courses breakdown
        var orderItems = await paymentsDb.OrderItems
            .AsNoTracking()
            .Where(i => i.Order.Status == OrderStatus.Paid)
            .ToListAsync(cancellationToken);

        var topSelling = orderItems
            .GroupBy(i => i.CourseId)
            .Select(g => new TopSellingCourseDto(
                CourseId: g.Key,
                CourseTitle: g.First().CourseTitle,
                InstructorName: g.First().InstructorName,
                Price: g.First().UnitPrice,
                SalesCount: g.Count(),
                TotalRevenue: g.Sum(x => x.UnitPrice)
            ))
            .OrderByDescending(x => x.SalesCount)
            .Take(5)
            .ToList();

        return new AdminStatisticsDto(
            totalRevenue,
            totalPaidOrders,
            totalUsers,
            publishedCourses,
            pendingCourses,
            activeEnrollments,
            topSelling
        );
    }
}

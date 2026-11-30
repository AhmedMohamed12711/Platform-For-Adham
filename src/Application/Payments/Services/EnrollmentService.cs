using Application.Common.Interfaces;
using Domain.Learning;
using Domain.Payments;
using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Services;

public class EnrollmentService(
    ILearningDbContext learningDb,
    ICatalogDbContext catalogDb,
    IPaymentsDbContext paymentsDb) : IEnrollmentService
{
    public async Task<EnrollmentGrantResult> GrantAsync(
        Order order,
        EnrollmentSource source,
        bool clearCart = true,
        CancellationToken cancellationToken = default)
    {
        var courseIds = order.Items.Select(i => i.CourseId).Distinct().ToList();
        var existingCourseIds = await learningDb.Enrollments
            .Where(e => e.StudentId == order.StudentId && courseIds.Contains(e.CourseId))
            .Select(e => e.CourseId)
            .ToListAsync(cancellationToken);

        var existingSet = existingCourseIds.ToHashSet();
        var newlyEnrolledCourseIds = new List<Guid>();

        foreach (var item in order.Items)
        {
            if (existingSet.Contains(item.CourseId))
                continue;

            learningDb.Enrollments.Add(new Enrollment
            {
                StudentId = order.StudentId,
                CourseId = item.CourseId,
                CourseTitle = item.CourseTitle,
                CourseSlug = item.CourseSlug,
                OrderId = order.Id,
                Source = source,
                GrantedAt = DateTime.UtcNow
            });

            existingSet.Add(item.CourseId);
            newlyEnrolledCourseIds.Add(item.CourseId);
        }

        if (newlyEnrolledCourseIds.Count > 0)
        {
            await IncrementEnrolledStudentsCountAsync(newlyEnrolledCourseIds, cancellationToken);
        }

        if (clearCart)
        {
            var cart = await paymentsDb.Carts
                .Include(c => c.Items)
                .FirstOrDefaultAsync(c => c.StudentId == order.StudentId, cancellationToken);

            if (cart != null && cart.Items.Count > 0)
            {
                paymentsDb.CartItems.RemoveRange(cart.Items);
                cart.CouponId = null;
                cart.UpdatedAt = DateTime.UtcNow;
            }
        }

        return new EnrollmentGrantResult(newlyEnrolledCourseIds.Count, existingCourseIds.Count);
    }

    public async Task IncrementEnrolledStudentsCountAsync(
        IEnumerable<Guid> courseIds,
        CancellationToken cancellationToken = default)
    {
        var ids = courseIds.Distinct().ToList();
        if (ids.Count == 0) return;

        if (catalogDb.Database.IsRelational())
        {
            await catalogDb.Courses
                .Where(c => ids.Contains(c.Id))
                .ExecuteUpdateAsync(
                    s => s.SetProperty(c => c.EnrolledStudentsCount, c => c.EnrolledStudentsCount + 1),
                    cancellationToken);
        }
        else
        {
            var courses = await catalogDb.Courses
                .Where(c => ids.Contains(c.Id))
                .ToListAsync(cancellationToken);

            foreach (var course in courses)
            {
                course.EnrolledStudentsCount++;
            }
        }
    }
}


using Application.Common.Interfaces;
using Application.Learning.Commands.Certificates;
using Domain.Payments;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.BackgroundJobs;

public class CertificateIssuingJob(
    ILearningDbContext learningDb,
    ILearningProgressDbContext progressDb,
    ICatalogDbContext catalogDb,
    IIdentityDbContext identityDb,
    IPaymentsDbContext paymentsDb,
    ISender sender,
    ILogger<CertificateIssuingJob> logger)
{
    public async Task IssueEligibleCertificatesAsync()
    {
        var now = DateTime.UtcNow;
        var enrollments = await learningDb.Enrollments
            .AsNoTracking()
            .Where(e => !e.IsRevoked && (e.ExpiresAt == null || e.ExpiresAt > now))
            .Where(e => !learningDb.Certificates.Any(c => c.EnrollmentId == e.Id))
            .ToListAsync();

        foreach (var enrollment in enrollments)
        {
            try
            {
                if (!await IsCertificateEligibleAsync(enrollment.Id, enrollment.StudentId, enrollment.CourseId))
                {
                    continue;
                }

                var studentName = await identityDb.Users
                    .AsNoTracking()
                    .Where(u => u.Id == enrollment.StudentId)
                    .Select(u => string.IsNullOrWhiteSpace(u.FullName) ? u.Email ?? "Student" : u.FullName)
                    .FirstOrDefaultAsync() ?? "Student";

                await sender.Send(new IssueCertificateCommand(
                    enrollment.StudentId,
                    enrollment.CourseId,
                    studentName));
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Failed to issue certificate for enrollment {EnrollmentId}, student {StudentId}, course {CourseId}.",
                    enrollment.Id,
                    enrollment.StudentId,
                    enrollment.CourseId);
            }
        }
    }

    public async Task IssueCertificateAsync(Guid studentId, Guid courseId, string studentName)
    {
        try
        {
            await sender.Send(new IssueCertificateCommand(studentId, courseId, studentName));
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Failed to issue queued certificate for student {StudentId}, course {CourseId}.",
                studentId,
                courseId);
            throw;
        }
    }

    public async Task CancelExpiredPendingOrdersAsync()
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-30);
        var orders = await paymentsDb.Orders
            .Include(o => o.Payments)
            .Where(o => o.Status == OrderStatus.Pending && o.CreatedAt <= cutoff)
            .ToListAsync();

        foreach (var order in orders)
        {
            order.Status = OrderStatus.Cancelled;
            foreach (var payment in order.Payments.Where(p => p.Status == PaymentStatus.Pending))
            {
                payment.Status = PaymentStatus.Cancelled;
                payment.ProcessedAt = DateTime.UtcNow;
            }
        }

        if (orders.Count > 0)
        {
            await paymentsDb.SaveChangesAsync();
            logger.LogInformation("Cancelled {OrderCount} expired pending order(s).", orders.Count);
        }
    }

    private async Task<bool> IsCertificateEligibleAsync(Guid enrollmentId, Guid studentId, Guid courseId)
    {
        var totalLessons = await catalogDb.Lessons
            .AsNoTracking()
            .CountAsync(l => l.Section.CourseId == courseId
                             && l.Section.Course.Status == Domain.Catalog.CourseStatus.Published);

        if (totalLessons == 0)
        {
            return false;
        }

        var completedLessons = await progressDb.LessonProgressRecords
            .AsNoTracking()
            .CountAsync(p => p.EnrollmentId == enrollmentId && p.IsCompleted);

        if (completedLessons < totalLessons)
        {
            return false;
        }

        var quizIds = await learningDb.Quizzes
            .AsNoTracking()
            .Where(q => q.CourseId == courseId)
            .Select(q => q.Id)
            .ToListAsync();

        foreach (var quizId in quizIds)
        {
            var passed = await learningDb.QuizAttempts
                .AsNoTracking()
                .AnyAsync(a => a.QuizId == quizId && a.StudentId == studentId && a.Passed);

            if (!passed)
            {
                return false;
            }
        }

        return true;
    }
}

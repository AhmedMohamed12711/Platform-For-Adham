using Application.Common.Interfaces;
using Application.Learning.Commands.Certificates;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.BackgroundJobs;

public class CertificateIssuingJob(
    ILearningDbContext learningDb,
    ILearningProgressDbContext progressDb,
    ICatalogDbContext catalogDb,
    IIdentityDbContext identityDb,
    ISender sender,
    ILogger<CertificateIssuingJob> logger)
{
    public async Task IssueEligibleCertificatesAsync()
    {
        var now = DateTime.UtcNow;

        // Keyset pagination on (GrantedAt, Id) so issuing certificates mid-loop never shifts offsets
        const int batchSize = 200;
        DateTime? lastGrantedAt = null;
        Guid? lastId = null;
        int processed = 0;

        while (true)
        {
            var query = learningDb.Enrollments
                .AsNoTracking()
                .Where(e => !e.IsRevoked && (e.ExpiresAt == null || e.ExpiresAt > now))
                .Where(e => !learningDb.Certificates.Any(c => c.EnrollmentId == e.Id));

            if (lastGrantedAt.HasValue && lastId.HasValue)
            {
                var cursorTime = lastGrantedAt.Value;
                var cursorId = lastId.Value;
                query = query.Where(e =>
                    e.GrantedAt > cursorTime ||
                    (e.GrantedAt == cursorTime && e.Id.CompareTo(cursorId) > 0));
            }

            var enrollments = await query
                .OrderBy(e => e.GrantedAt)
                .ThenBy(e => e.Id)
                .Take(batchSize)
                .ToListAsync();

            if (enrollments.Count == 0)
            {
                break;
            }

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

                    processed++;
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

            var last = enrollments[^1];
            lastGrantedAt = last.GrantedAt;
            lastId = last.Id;

            // If we got fewer than batchSize, we've processed everything
            if (enrollments.Count < batchSize)
            {
                break;
            }
        }

        if (processed > 0)
        {
            logger.LogInformation("Issued {Count} certificate(s) in this run.", processed);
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

    private async Task<bool> IsCertificateEligibleAsync(Guid enrollmentId, Guid studentId, Guid courseId)
    {
        // Count lessons in the published course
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

        // Clamp: completed cannot exceed total (progress cannot exceed 100%)
        completedLessons = Math.Min(completedLessons, totalLessons);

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

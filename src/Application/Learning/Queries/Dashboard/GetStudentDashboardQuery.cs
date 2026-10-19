using Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Learning.Queries.Dashboard;

/// <summary>Student learning dashboard — enrolled courses with progress and certificates.</summary>
public record GetStudentDashboardQuery(Guid StudentId) : IRequest<StudentDashboardDto>;

public record StudentDashboardDto(
    int TotalEnrolledCourses,
    int CompletedCourses,
    int CertificatesEarned,
    IReadOnlyList<EnrolledCourseProgressDto> Courses,
    IReadOnlyList<RecentActivityDto> RecentActivity);

public record EnrolledCourseProgressDto(
    Guid CourseId,
    string CourseTitle,
    string CourseSlug,
    string? ThumbnailUrl,
    double CompletionPercentage,
    int CompletedLessons,
    int TotalLessons,
    DateTime EnrolledAt,
    DateTime? LastAccessedAt,
    bool HasCertificate,
    string? CertificateCode);

public record RecentActivityDto(
    Guid CourseId,
    string CourseTitle,
    string ActivityType, // "lesson_completed", "quiz_passed", "certificate_earned"
    DateTime OccurredAt);

public class GetStudentDashboardQueryHandler(
    ILearningDbContext learningDb,
    ILearningProgressDbContext progressDb,
    ICatalogDbContext catalogDb)
    : IRequestHandler<GetStudentDashboardQuery, StudentDashboardDto>
{
    public async Task<StudentDashboardDto> Handle(GetStudentDashboardQuery request, CancellationToken cancellationToken)
    {
        var enrollments = await learningDb.Enrollments
            .AsNoTracking()
            .Where(e => e.StudentId == request.StudentId && !e.IsRevoked)
            .OrderByDescending(e => e.GrantedAt)
            .ToListAsync(cancellationToken);

        var certificates = await learningDb.Certificates
            .AsNoTracking()
            .Where(c => c.StudentId == request.StudentId)
            .ToDictionaryAsync(c => c.CourseId, c => c.VerificationCode, cancellationToken);

        var courseProgressList = new List<EnrolledCourseProgressDto>();
        var recentActivity = new List<RecentActivityDto>();
        int completedCourses = 0;

        foreach (var enrollment in enrollments)
        {
            // Get total lessons from catalog
            var totalLessons = await catalogDb.Lessons
                .AsNoTracking()
                .CountAsync(l => l.Section.CourseId == enrollment.CourseId, cancellationToken);

            // Get completed lessons
            var completedLessons = await progressDb.LessonProgressRecords
                .AsNoTracking()
                .CountAsync(p => p.EnrollmentId == enrollment.Id && p.IsCompleted, cancellationToken);

            double completionPct = totalLessons > 0
                ? Math.Round((double)completedLessons / totalLessons * 100, 1)
                : 0;

            if (completionPct >= 100) completedCourses++;

            // Get thumbnail from catalog
            var course = await catalogDb.Courses
                .AsNoTracking()
                .Where(c => c.Id == enrollment.CourseId)
                .Select(c => new { c.ThumbnailUrl })
                .FirstOrDefaultAsync(cancellationToken);

            var hasCert = certificates.TryGetValue(enrollment.CourseId, out var certCode);

            courseProgressList.Add(new EnrolledCourseProgressDto(
                enrollment.CourseId,
                enrollment.CourseTitle,
                enrollment.CourseSlug,
                course?.ThumbnailUrl,
                completionPct,
                completedLessons,
                totalLessons,
                enrollment.GrantedAt,
                enrollment.LastAccessedAt,
                hasCert,
                certCode
            ));

            // Recent progress activity
            var recentLessons = await progressDb.LessonProgressRecords
                .AsNoTracking()
                .Where(p => p.EnrollmentId == enrollment.Id && p.IsCompleted && p.CompletedAt != null)
                .OrderByDescending(p => p.CompletedAt)
                .Take(3)
                .ToListAsync(cancellationToken);

            foreach (var lp in recentLessons)
            {
                recentActivity.Add(new RecentActivityDto(
                    enrollment.CourseId, enrollment.CourseTitle,
                    "lesson_completed", lp.CompletedAt!.Value));
            }
        }

        // Add certificate activity
        var certActivities = await learningDb.Certificates
            .AsNoTracking()
            .Where(c => c.StudentId == request.StudentId)
            .OrderByDescending(c => c.IssuedAt)
            .Take(5)
            .ToListAsync(cancellationToken);

        foreach (var cert in certActivities)
        {
            recentActivity.Add(new RecentActivityDto(
                cert.CourseId, cert.CourseTitle,
                "certificate_earned", cert.IssuedAt));
        }

        // Sort recent activity by date, take top 10
        var sortedActivity = recentActivity
            .OrderByDescending(a => a.OccurredAt)
            .Take(10)
            .ToList();

        return new StudentDashboardDto(
            enrollments.Count,
            completedCourses,
            certificates.Count,
            courseProgressList,
            sortedActivity
        );
    }
}

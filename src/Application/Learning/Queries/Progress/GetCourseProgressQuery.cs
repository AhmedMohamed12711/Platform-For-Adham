using Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Learning.Queries.Progress;

public record GetCourseProgressQuery(Guid StudentId, Guid CourseId) : IRequest<CourseProgressSummaryDto>;

public record CourseProgressSummaryDto(
    Guid StudentId,
    Guid CourseId,
    DateTime EnrolledAt,
    DateTime? LastAccessedAt,
    int TotalLessons,
    int CompletedLessonsCount,
    double CompletionPercentage,
    bool AllQuizzesPassed,
    List<LessonProgressItemDto> Lessons);

public record LessonProgressItemDto(
    Guid LessonId,
    int WatchedSeconds,
    bool IsCompleted,
    DateTime? CompletedAt,
    DateTime LastWatchedAt);

public class GetCourseProgressQueryHandler(
    ILearningDbContext learningDb,
    ILearningProgressDbContext progressDb,
    ICatalogDbContext catalogDb) : IRequestHandler<GetCourseProgressQuery, CourseProgressSummaryDto>
{
    public async Task<CourseProgressSummaryDto> Handle(GetCourseProgressQuery request, CancellationToken cancellationToken)
    {
        var enrollment = await learningDb.Enrollments
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.StudentId == request.StudentId && e.CourseId == request.CourseId, cancellationToken);

        if (enrollment == null)
        {
            throw new InvalidOperationException("Student is not enrolled in this course.");
        }

        // Get total lesson count from Catalog (cross-module query)
        var totalLessons = await catalogDb.Lessons
            .AsNoTracking()
            .CountAsync(l => l.Section.CourseId == request.CourseId, cancellationToken);

        var progressList = await progressDb.LessonProgressRecords
            .AsNoTracking()
            .Where(p => p.EnrollmentId == enrollment.Id)
            .ToListAsync(cancellationToken);

        var completedCount = Math.Min(progressList.Count(p => p.IsCompleted), totalLessons);
        double completionPercent = totalLessons > 0 ? Math.Clamp(Math.Round((double)completedCount / totalLessons * 100, 2), 0.0, 100.0) : 0;

        // Check all quizzes passed
        var courseQuizzes = await learningDb.Quizzes
            .AsNoTracking()
            .Where(q => q.CourseId == request.CourseId)
            .Select(q => new { q.Id, q.PassingScorePercentage })
            .ToListAsync(cancellationToken);

        bool allQuizzesPassed = true;
        foreach (var quiz in courseQuizzes)
        {
            var bestAttempt = await learningDb.QuizAttempts
                .AsNoTracking()
                .Where(a => a.QuizId == quiz.Id && a.StudentId == request.StudentId && a.Passed)
                .AnyAsync(cancellationToken);

            if (!bestAttempt) { allQuizzesPassed = false; break; }
        }

        // If no quizzes exist, consider them "passed"
        if (courseQuizzes.Count == 0) allQuizzesPassed = true;

        var lessonItems = progressList.Select(p => new LessonProgressItemDto(
            p.LessonId,
            p.WatchedSeconds,
            p.IsCompleted,
            p.CompletedAt,
            p.LastWatchedAt
        )).ToList();

        return new CourseProgressSummaryDto(
            enrollment.StudentId,
            enrollment.CourseId,
            enrollment.EnrolledAt,
            enrollment.LastAccessedAt,
            totalLessons,
            completedCount,
            completionPercent,
            allQuizzesPassed,
            lessonItems
        );
    }
}

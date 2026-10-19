using Application.Common.Interfaces;
using Application.Common.Security;
using Domain.Catalog;
using Domain.Learning;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Learning.Commands.Progress;

public record RecordLessonProgressCommand(
    Guid StudentId,
    Guid CourseId,
    Guid LessonId,
    int WatchedSeconds,
    bool MarkAsCompleted = false) : IRequest<LessonProgressDto>;

public record LessonProgressDto(
    Guid LessonId,
    int WatchedSeconds,
    bool IsCompleted,
    DateTime LastWatchedAt,
    double CourseCompletionPercentage);

public class RecordLessonProgressCommandValidator : AbstractValidator<RecordLessonProgressCommand>
{
    public RecordLessonProgressCommandValidator(ICatalogDbContext catalogDb)
    {
        RuleFor(x => x.StudentId).NotEmpty();
        RuleFor(x => x.CourseId).NotEmpty();
        RuleFor(x => x.LessonId).NotEmpty();
        RuleFor(x => x.WatchedSeconds).GreaterThanOrEqualTo(0);
        RuleFor(x => x).MustAsync(async (command, cancellationToken) =>
            await catalogDb.Lessons.AsNoTracking().AnyAsync(l =>
                l.Id == command.LessonId &&
                l.Section.CourseId == command.CourseId &&
                l.Section.Course.Status == CourseStatus.Published,
                cancellationToken))
            .WithMessage("Lesson does not exist in a published course.");
    }
}

public class RecordLessonProgressCommandHandler(
    ILearningDbContext learningDb,
    ILearningProgressDbContext progressDb,
    ICatalogDbContext catalogDb,
    IBackgroundJobScheduler? backgroundJobs = null,
    IIdentityDbContext? identityDb = null,
    ICurrentUserService? currentUser = null) : IRequestHandler<RecordLessonProgressCommand, LessonProgressDto>
{
    public async Task<LessonProgressDto> Handle(RecordLessonProgressCommand request, CancellationToken cancellationToken)
    {
        var studentId = CurrentUserGuard.ResolveUserId(currentUser, request.StudentId, "student");

        var totalPublishedLessons = await catalogDb.Lessons
            .AsNoTracking()
            .CountAsync(l => l.Section.CourseId == request.CourseId
                             && l.Section.Course.Status == CourseStatus.Published,
                cancellationToken);

        var lessonExists = await catalogDb.Lessons
            .AsNoTracking()
            .AnyAsync(l => l.Id == request.LessonId
                           && l.Section.CourseId == request.CourseId
                           && l.Section.Course.Status == CourseStatus.Published,
                cancellationToken);

        if (!lessonExists)
        {
            throw new KeyNotFoundException("Lesson does not exist in this published course.");
        }

        // 1. Verify enrollment
        var enrollment = await learningDb.Enrollments
            .FirstOrDefaultAsync(e => e.StudentId == studentId && e.CourseId == request.CourseId, cancellationToken);

        if (enrollment == null)
        {
            throw new InvalidOperationException("Student is not enrolled in this course.");
        }

        if (!enrollment.IsActive)
        {
            throw new InvalidOperationException("Enrollment is not active.");
        }

        // 2. Find or create LessonProgress
        var progressRecord = await progressDb.LessonProgressRecords
            .FirstOrDefaultAsync(p => p.EnrollmentId == enrollment.Id && p.LessonId == request.LessonId, cancellationToken);

        if (progressRecord == null)
        {
            progressRecord = new LessonProgress
            {
                EnrollmentId = enrollment.Id,
                StudentId = studentId,
                CourseId = request.CourseId,
                LessonId = request.LessonId,
                WatchedSeconds = request.WatchedSeconds,
                IsCompleted = request.MarkAsCompleted,
                CompletedAt = request.MarkAsCompleted ? DateTime.UtcNow : null,
                LastWatchedAt = DateTime.UtcNow
            };
            progressDb.LessonProgressRecords.Add(progressRecord);
        }
        else
        {
            progressRecord.WatchedSeconds = Math.Max(progressRecord.WatchedSeconds, request.WatchedSeconds);
            if (request.MarkAsCompleted)
            {
                progressRecord.IsCompleted = true;
                progressRecord.CompletedAt ??= DateTime.UtcNow;
            }
            progressRecord.LastWatchedAt = DateTime.UtcNow;
        }

        await progressDb.SaveChangesAsync(cancellationToken);

        // 3. Calculate total course progress against the published Catalog lesson count.
        var completedCount = await progressDb.LessonProgressRecords
            .CountAsync(p => p.EnrollmentId == enrollment.Id && p.IsCompleted, cancellationToken);
        double completionPercent = totalPublishedLessons == 0
            ? 0
            : Math.Round((double)completedCount / totalPublishedLessons * 100, 2);

        // Update enrollment timestamp
        enrollment.LastAccessedAt = DateTime.UtcNow;
        await learningDb.SaveChangesAsync(cancellationToken);

        if (completionPercent >= 100 &&
            await AllCourseQuizzesPassedAsync(studentId, request.CourseId, cancellationToken))
        {
            var studentName = await ResolveStudentNameAsync(studentId, cancellationToken);
            backgroundJobs?.EnqueueCertificateIssuing(studentId, request.CourseId, studentName);
        }

        return new LessonProgressDto(
            progressRecord.LessonId,
            progressRecord.WatchedSeconds,
            progressRecord.IsCompleted,
            progressRecord.LastWatchedAt,
            completionPercent
        );
    }

    private async Task<bool> AllCourseQuizzesPassedAsync(Guid studentId, Guid courseId, CancellationToken cancellationToken)
    {
        var quizIds = await learningDb.Quizzes
            .AsNoTracking()
            .Where(q => q.CourseId == courseId)
            .Select(q => q.Id)
            .ToListAsync(cancellationToken);

        foreach (var quizId in quizIds)
        {
            var passed = await learningDb.QuizAttempts
                .AsNoTracking()
                .AnyAsync(a => a.StudentId == studentId && a.QuizId == quizId && a.Passed, cancellationToken);

            if (!passed)
            {
                return false;
            }
        }

        return true;
    }

    private async Task<string> ResolveStudentNameAsync(Guid studentId, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(currentUser?.FullName))
        {
            return currentUser!.FullName!;
        }

        if (!string.IsNullOrWhiteSpace(currentUser?.Email))
        {
            return currentUser!.Email!;
        }

        if (identityDb == null)
        {
            return "Student";
        }

        return await identityDb.Users
            .AsNoTracking()
            .Where(u => u.Id == studentId)
            .Select(u => string.IsNullOrWhiteSpace(u.FullName) ? u.Email ?? "Student" : u.FullName)
            .FirstOrDefaultAsync(cancellationToken) ?? "Student";
    }
}

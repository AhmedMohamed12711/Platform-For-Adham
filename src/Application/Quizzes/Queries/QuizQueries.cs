using Application.Common.Interfaces;
using Application.Quizzes.Commands;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Quizzes.Queries;

// ─── Get Course Quizzes ────────────────────────────────────────────────────────

public record GetCourseQuizzesQuery(Guid CourseId) : IRequest<IReadOnlyList<QuizDetailDto>>;

public class GetCourseQuizzesQueryHandler(ILearningDbContext learningDb)
    : IRequestHandler<GetCourseQuizzesQuery, IReadOnlyList<QuizDetailDto>>
{
    public async Task<IReadOnlyList<QuizDetailDto>> Handle(GetCourseQuizzesQuery request, CancellationToken cancellationToken)
    {
        return await learningDb.Quizzes
            .AsNoTracking()
            .Where(q => q.CourseId == request.CourseId)
            .Include(q => q.Questions)
            .Select(q => new QuizDetailDto(
                q.Id, q.CourseId, q.Title, q.Description,
                q.PassingScorePercentage, q.MaxAttempts, q.Questions.Count))
            .ToListAsync(cancellationToken);
    }
}

// ─── Get Quiz With Questions (for enrolled students) ───────────────────────────

public record GetQuizQuestionsQuery(Guid QuizId, Guid StudentId) : IRequest<QuizWithQuestionsDto>;

public record QuizWithQuestionsDto(
    Guid Id,
    string Title,
    string Description,
    int PassingScorePercentage,
    int MaxAttempts,
    int RemainingAttempts,
    IReadOnlyList<QuizQuestionViewDto> Questions);

public record QuizQuestionViewDto(
    Guid Id,
    string QuestionText,
    IReadOnlyList<QuizOptionViewDto> Options);

public record QuizOptionViewDto(Guid Id, string OptionText);

public class GetQuizQuestionsQueryHandler(ILearningDbContext learningDb)
    : IRequestHandler<GetQuizQuestionsQuery, QuizWithQuestionsDto>
{
    public async Task<QuizWithQuestionsDto> Handle(GetQuizQuestionsQuery request, CancellationToken cancellationToken)
    {
        var quiz = await learningDb.Quizzes
            .AsNoTracking()
            .Include(q => q.Questions).ThenInclude(q => q.Options)
            .FirstOrDefaultAsync(q => q.Id == request.QuizId, cancellationToken);

        if (quiz == null)
            throw new KeyNotFoundException("Quiz not found.");

        // Check enrollment
        var isEnrolled = await learningDb.Enrollments
            .AsNoTracking()
            .AnyAsync(e => e.StudentId == request.StudentId && e.CourseId == quiz.CourseId, cancellationToken);

        if (!isEnrolled)
            throw new UnauthorizedAccessException("Student is not enrolled in this course.");

        // Check remaining attempts
        var attemptCount = await learningDb.QuizAttempts
            .AsNoTracking()
            .CountAsync(a => a.QuizId == request.QuizId && a.StudentId == request.StudentId, cancellationToken);

        var remaining = quiz.MaxAttempts > 0 ? quiz.MaxAttempts - attemptCount : int.MaxValue;

        if (remaining <= 0)
            throw new InvalidOperationException("No remaining attempts for this quiz.");

        // Return questions WITHOUT correct answers
        var questions = quiz.Questions.Select(q => new QuizQuestionViewDto(
            q.Id,
            q.QuestionText,
            q.Options.Select(o => new QuizOptionViewDto(o.Id, o.OptionText)).ToList()
        )).ToList();

        return new QuizWithQuestionsDto(
            quiz.Id, quiz.Title, quiz.Description,
            quiz.PassingScorePercentage, quiz.MaxAttempts, remaining,
            questions
        );
    }
}

// ─── Get Student Quiz Attempts ─────────────────────────────────────────────────

public record GetMyQuizAttemptsQuery(Guid StudentId, Guid CourseId) : IRequest<IReadOnlyList<QuizAttemptSummaryDto>>;

public record QuizAttemptSummaryDto(
    Guid AttemptId,
    Guid QuizId,
    string QuizTitle,
    int ScorePercentage,
    bool Passed,
    DateTime AttemptedAt);

public class GetMyQuizAttemptsQueryHandler(ILearningDbContext learningDb)
    : IRequestHandler<GetMyQuizAttemptsQuery, IReadOnlyList<QuizAttemptSummaryDto>>
{
    public async Task<IReadOnlyList<QuizAttemptSummaryDto>> Handle(GetMyQuizAttemptsQuery request, CancellationToken cancellationToken)
    {
        var quizzes = await learningDb.Quizzes
            .AsNoTracking()
            .Where(q => q.CourseId == request.CourseId)
            .ToDictionaryAsync(q => q.Id, q => q.Title, cancellationToken);

        var quizIds = quizzes.Keys.ToList();

        var attempts = await learningDb.QuizAttempts
            .AsNoTracking()
            .Where(a => a.StudentId == request.StudentId && quizIds.Contains(a.QuizId))
            .OrderByDescending(a => a.AttemptedAt)
            .ToListAsync(cancellationToken);

        return attempts.Select(a => new QuizAttemptSummaryDto(
            a.Id, a.QuizId,
            quizzes.TryGetValue(a.QuizId, out var title) ? title : "Quiz",
            a.ScorePercentage, a.Passed, a.AttemptedAt
        )).ToList();
    }
}

using System.Text.Json;
using Application.Common.Interfaces;
using Application.Common.Security;
using Domain.Quizzes;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Quizzes.Commands;

public record SubmitQuizAttemptCommand(
    Guid StudentId,
    Guid QuizId,
    Dictionary<Guid, int> QuestionAnswers) : IRequest<QuizAttemptResultDto>;

public record QuizAttemptResultDto(
    Guid AttemptId,
    Guid QuizId,
    int ScorePercentage,
    int PassingScorePercentage,
    bool Passed,
    int CorrectAnswersCount,
    int TotalQuestionsCount,
    DateTime AttemptedAt);

public class SubmitQuizAttemptCommandValidator : AbstractValidator<SubmitQuizAttemptCommand>
{
    public SubmitQuizAttemptCommandValidator()
    {
        RuleFor(x => x.StudentId).NotEmpty();
        RuleFor(x => x.QuizId).NotEmpty();
        RuleFor(x => x.QuestionAnswers).NotNull();
    }
}

public class SubmitQuizAttemptCommandHandler(
    ILearningDbContext learningDb,
    ICurrentUserService? currentUser = null)
    : IRequestHandler<SubmitQuizAttemptCommand, QuizAttemptResultDto>
{
    public async Task<QuizAttemptResultDto> Handle(SubmitQuizAttemptCommand request, CancellationToken cancellationToken)
    {
        var studentId = CurrentUserGuard.ResolveUserId(currentUser, request.StudentId, "student");

        var quiz = await learningDb.Quizzes
            .AsNoTracking()
            .Include(q => q.Questions)
            .FirstOrDefaultAsync(q => q.Id == request.QuizId, cancellationToken);

        if (quiz == null)
        {
            throw new KeyNotFoundException("Quiz not found.");
        }

        // Check enrollment
        var isEnrolled = await learningDb.Enrollments
            .AsNoTracking()
            .AnyAsync(e => e.StudentId == studentId && e.CourseId == quiz.CourseId, cancellationToken);

        if (!isEnrolled)
        {
            throw new UnauthorizedAccessException("Student is not enrolled in this course.");
        }

        // Server-side grading
        int correctCount = 0;
        int totalQuestions = quiz.Questions.Count;

        foreach (var question in quiz.Questions)
        {
            if (request.QuestionAnswers.TryGetValue(question.Id, out var selectedIndex) &&
                selectedIndex == question.CorrectOptionIndex)
            {
                correctCount++;
            }
        }

        int scorePercentage = totalQuestions > 0 ? (int)Math.Round((double)correctCount / totalQuestions * 100) : 0;
        bool passed = scorePercentage >= quiz.PassingScorePercentage;

        var attempt = new QuizAttempt
        {
            Id = Guid.NewGuid(),
            QuizId = quiz.Id,
            StudentId = studentId,
            ScorePercentage = scorePercentage,
            Passed = passed,
            AttemptedAt = DateTime.UtcNow,
            AnswersJson = JsonSerializer.Serialize(request.QuestionAnswers)
        };

        learningDb.QuizAttempts.Add(attempt);
        await learningDb.SaveChangesAsync(cancellationToken);

        return new QuizAttemptResultDto(
            attempt.Id,
            quiz.Id,
            scorePercentage,
            quiz.PassingScorePercentage,
            passed,
            correctCount,
            totalQuestions,
            attempt.AttemptedAt
        );
    }
}

using Application.Common.Interfaces;
using Application.Common.Security;
using FluentValidation;
using Domain.Quizzes;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Quizzes.Commands;

public record CreateQuizCommand(
    Guid InstructorId,
    Guid CourseId,
    string Title,
    string Description,
    int PassingScorePercentage,
    int MaxAttempts,
    List<QuizQuestionDto> Questions) : IRequest<QuizDetailDto>;

public record QuizQuestionDto(
    string QuestionText,
    List<string> Options,
    int CorrectOptionIndex);

public record QuizDetailDto(
    Guid Id,
    Guid CourseId,
    string Title,
    string Description,
    int PassingScorePercentage,
    int MaxAttempts,
    int QuestionCount);

public class CreateQuizCommandValidator : AbstractValidator<CreateQuizCommand>
{
    public CreateQuizCommandValidator()
    {
        RuleFor(x => x.InstructorId).NotEmpty();
        RuleFor(x => x.CourseId).NotEmpty();
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(1000);
        RuleFor(x => x.PassingScorePercentage).InclusiveBetween(0, 100);
        RuleFor(x => x.MaxAttempts).GreaterThan(0);
        RuleFor(x => x.Questions).NotEmpty();
        RuleForEach(x => x.Questions).ChildRules(q =>
        {
            q.RuleFor(x => x.QuestionText).NotEmpty().MaximumLength(1000);
            q.RuleFor(x => x.Options).NotNull().Must(o => o.Count >= 2)
                .WithMessage("Each question must have at least two options.");
            q.RuleFor(x => x.CorrectOptionIndex).GreaterThanOrEqualTo(0);
        });
    }
}

public class CreateQuizCommandHandler(
    ILearningDbContext learningDb,
    ICatalogDbContext catalogDb,
    ICurrentUserService? currentUser = null)
    : IRequestHandler<CreateQuizCommand, QuizDetailDto>
{
    public async Task<QuizDetailDto> Handle(CreateQuizCommand request, CancellationToken cancellationToken)
    {
        var instructorId = CurrentUserGuard.ResolveUserId(currentUser, request.InstructorId, "instructor", allowAdmin: true);
        var ownsCourse = await catalogDb.Courses
            .AsNoTracking()
            .AnyAsync(c => c.Id == request.CourseId &&
                           (c.InstructorId == instructorId ||
                            (currentUser != null && currentUser.Roles.Contains("Admin", StringComparer.OrdinalIgnoreCase))),
                cancellationToken);

        if (!ownsCourse)
        {
            throw new UnauthorizedAccessException("You are not authorized to create quizzes for this course.");
        }

        foreach (var question in request.Questions)
        {
            if (question.CorrectOptionIndex >= question.Options.Count)
            {
                throw new InvalidOperationException("Correct option index is outside the options range.");
            }
        }

        var quiz = new Quiz
        {
            Id = Guid.NewGuid(),
            CourseId = request.CourseId,
            Title = request.Title,
            Description = request.Description,
            PassingScorePercentage = request.PassingScorePercentage,
            MaxAttempts = request.MaxAttempts,
            Questions = request.Questions.Select(q => new QuizQuestion
            {
                Id = Guid.NewGuid(),
                QuestionText = q.QuestionText,
                CorrectOptionIndex = q.CorrectOptionIndex,
                Options = q.Options.Select(o => new QuizOption
                {
                    Id = Guid.NewGuid(),
                    OptionText = o
                }).ToList()
            }).ToList()
        };

        learningDb.Quizzes.Add(quiz);
        await learningDb.SaveChangesAsync(cancellationToken);

        return new QuizDetailDto(
            quiz.Id,
            quiz.CourseId,
            quiz.Title,
            quiz.Description,
            quiz.PassingScorePercentage,
            quiz.MaxAttempts,
            quiz.Questions.Count
        );
    }
}

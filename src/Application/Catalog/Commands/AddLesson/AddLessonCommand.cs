using Application.Common.Interfaces;
using Domain.Catalog;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Commands.AddLesson;

public record AddLessonCommand(
    Guid SectionId,
    Guid InstructorId,
    string Title,
    string? VideoUrl,
    int DurationMinutes,
    bool IsPreview,
    int Order,
    LessonType Type = LessonType.Video,
    string? ContentText = null
) : IRequest<Guid>;

public class AddLessonCommandValidator : AbstractValidator<AddLessonCommand>
{
    public AddLessonCommandValidator()
    {
        RuleFor(x => x.SectionId).NotEmpty();
        RuleFor(x => x.InstructorId).NotEmpty();
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.DurationMinutes).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Order).GreaterThanOrEqualTo(0);
    }
}

public class AddLessonCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<AddLessonCommand, Guid>
{
    public async Task<Guid> Handle(AddLessonCommand request, CancellationToken cancellationToken)
    {
        var section = await dbContext.Sections
            .Include(s => s.Course)
            .FirstOrDefaultAsync(s => s.Id == request.SectionId, cancellationToken);

        if (section == null)
        {
            throw new KeyNotFoundException($"Section '{request.SectionId}' not found.");
        }

        if (section.Course.InstructorId != request.InstructorId)
        {
            throw new UnauthorizedAccessException("You are not authorized to edit this course.");
        }

        var lesson = new Lesson
        {
            SectionId = request.SectionId,
            Title = request.Title,
            VideoUrl = request.VideoUrl,
            DurationMinutes = request.DurationMinutes,
            IsPreview = request.IsPreview,
            Order = request.Order,
            Type = request.Type,
            ContentText = request.ContentText
        };

        dbContext.Lessons.Add(lesson);

        // Update total course duration
        section.Course.DurationMinutes += request.DurationMinutes;

        await dbContext.SaveChangesAsync(cancellationToken);

        return lesson.Id;
    }
}

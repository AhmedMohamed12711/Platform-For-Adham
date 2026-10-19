using Application.Common.Interfaces;
using Domain.Catalog;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Commands.ManageSections;

// ─── Update Section ───────────────────────────────────────────────────────────

public record UpdateSectionCommand(Guid SectionId, Guid InstructorId, string? Title, int? Order) : IRequest<bool>;

public class UpdateSectionCommandValidator : AbstractValidator<UpdateSectionCommand>
{
    public UpdateSectionCommandValidator()
    {
        RuleFor(x => x.SectionId).NotEmpty();
        RuleFor(x => x.InstructorId).NotEmpty();
        RuleFor(x => x.Title).MaximumLength(200).When(x => x.Title != null);
        RuleFor(x => x.Order).GreaterThanOrEqualTo(0).When(x => x.Order.HasValue);
    }
}

public class UpdateSectionCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<UpdateSectionCommand, bool>
{
    public async Task<bool> Handle(UpdateSectionCommand request, CancellationToken cancellationToken)
    {
        var section = await dbContext.Sections
            .Include(s => s.Course)
            .FirstOrDefaultAsync(s => s.Id == request.SectionId, cancellationToken);

        if (section == null)
            throw new KeyNotFoundException($"Section '{request.SectionId}' not found.");

        if (section.Course.InstructorId != request.InstructorId)
            throw new UnauthorizedAccessException("You are not authorized to edit this course.");

        if (request.Title != null) section.Title = request.Title;
        if (request.Order.HasValue) section.Order = request.Order.Value;

        section.Course.UpdatedAt = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

// ─── Delete Section ───────────────────────────────────────────────────────────

public record DeleteSectionCommand(Guid SectionId, Guid InstructorId) : IRequest<bool>;

public class DeleteSectionCommandValidator : AbstractValidator<DeleteSectionCommand>
{
    public DeleteSectionCommandValidator()
    {
        RuleFor(x => x.SectionId).NotEmpty();
        RuleFor(x => x.InstructorId).NotEmpty();
    }
}

public class DeleteSectionCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<DeleteSectionCommand, bool>
{
    public async Task<bool> Handle(DeleteSectionCommand request, CancellationToken cancellationToken)
    {
        var section = await dbContext.Sections
            .Include(s => s.Course)
            .Include(s => s.Lessons)
            .FirstOrDefaultAsync(s => s.Id == request.SectionId, cancellationToken);

        if (section == null)
            throw new KeyNotFoundException($"Section '{request.SectionId}' not found.");

        if (section.Course.InstructorId != request.InstructorId)
            throw new UnauthorizedAccessException("You are not authorized to edit this course.");

        // Subtract lesson durations from course total
        var totalDuration = section.Lessons.Sum(l => l.DurationMinutes);
        section.Course.DurationMinutes = Math.Max(0, section.Course.DurationMinutes - totalDuration);
        section.Course.UpdatedAt = DateTime.UtcNow;

        dbContext.Sections.Remove(section); // Cascade deletes lessons
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

// ─── Update Lesson ────────────────────────────────────────────────────────────

public record UpdateLessonCommand(
    Guid LessonId,
    Guid InstructorId,
    string? Title,
    string? VideoUrl,
    int? DurationMinutes,
    bool? IsPreview,
    int? Order,
    LessonType? Type,
    string? ContentText
) : IRequest<bool>;

public class UpdateLessonCommandValidator : AbstractValidator<UpdateLessonCommand>
{
    public UpdateLessonCommandValidator()
    {
        RuleFor(x => x.LessonId).NotEmpty();
        RuleFor(x => x.InstructorId).NotEmpty();
        RuleFor(x => x.Title).MaximumLength(200).When(x => x.Title != null);
        RuleFor(x => x.DurationMinutes).GreaterThanOrEqualTo(0).When(x => x.DurationMinutes.HasValue);
        RuleFor(x => x.Order).GreaterThanOrEqualTo(0).When(x => x.Order.HasValue);
    }
}

public class UpdateLessonCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<UpdateLessonCommand, bool>
{
    public async Task<bool> Handle(UpdateLessonCommand request, CancellationToken cancellationToken)
    {
        var lesson = await dbContext.Lessons
            .Include(l => l.Section).ThenInclude(s => s.Course)
            .FirstOrDefaultAsync(l => l.Id == request.LessonId, cancellationToken);

        if (lesson == null)
            throw new KeyNotFoundException($"Lesson '{request.LessonId}' not found.");

        if (lesson.Section.Course.InstructorId != request.InstructorId)
            throw new UnauthorizedAccessException("You are not authorized to edit this course.");

        // Track duration change for course total
        var oldDuration = lesson.DurationMinutes;

        if (request.Title != null) lesson.Title = request.Title;
        if (request.VideoUrl != null) lesson.VideoUrl = request.VideoUrl;
        if (request.DurationMinutes.HasValue) lesson.DurationMinutes = request.DurationMinutes.Value;
        if (request.IsPreview.HasValue) lesson.IsPreview = request.IsPreview.Value;
        if (request.Order.HasValue) lesson.Order = request.Order.Value;
        if (request.Type.HasValue) lesson.Type = request.Type.Value;
        if (request.ContentText != null) lesson.ContentText = request.ContentText;

        // Update course total duration
        var durationDiff = lesson.DurationMinutes - oldDuration;
        lesson.Section.Course.DurationMinutes += durationDiff;
        lesson.Section.Course.UpdatedAt = DateTime.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

// ─── Delete Lesson ────────────────────────────────────────────────────────────

public record DeleteLessonCommand(Guid LessonId, Guid InstructorId) : IRequest<bool>;

public class DeleteLessonCommandValidator : AbstractValidator<DeleteLessonCommand>
{
    public DeleteLessonCommandValidator()
    {
        RuleFor(x => x.LessonId).NotEmpty();
        RuleFor(x => x.InstructorId).NotEmpty();
    }
}

public class DeleteLessonCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<DeleteLessonCommand, bool>
{
    public async Task<bool> Handle(DeleteLessonCommand request, CancellationToken cancellationToken)
    {
        var lesson = await dbContext.Lessons
            .Include(l => l.Section).ThenInclude(s => s.Course)
            .FirstOrDefaultAsync(l => l.Id == request.LessonId, cancellationToken);

        if (lesson == null)
            throw new KeyNotFoundException($"Lesson '{request.LessonId}' not found.");

        if (lesson.Section.Course.InstructorId != request.InstructorId)
            throw new UnauthorizedAccessException("You are not authorized to edit this course.");

        // Subtract duration
        lesson.Section.Course.DurationMinutes = Math.Max(0, lesson.Section.Course.DurationMinutes - lesson.DurationMinutes);
        lesson.Section.Course.UpdatedAt = DateTime.UtcNow;

        dbContext.Lessons.Remove(lesson); // Cascade deletes assets
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

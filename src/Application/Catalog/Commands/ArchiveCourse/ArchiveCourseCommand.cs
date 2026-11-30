using Application.Common.Interfaces;
using Domain.Catalog;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Commands.ArchiveCourse;

/// <summary>Archives a course (soft-delete). Does NOT hard-delete if students are enrolled.</summary>
public record ArchiveCourseCommand(Guid CourseId, Guid RequesterId, bool IsAdmin = false) : IRequest<bool>;

public class ArchiveCourseCommandValidator : AbstractValidator<ArchiveCourseCommand>
{
    public ArchiveCourseCommandValidator()
    {
        RuleFor(x => x.CourseId).NotEmpty();
        RuleFor(x => x.RequesterId).NotEmpty();
    }
}

public class ArchiveCourseCommandHandler(ICatalogDbContext dbContext, ICacheService? cache = null)
    : IRequestHandler<ArchiveCourseCommand, bool>
{
    public async Task<bool> Handle(ArchiveCourseCommand request, CancellationToken cancellationToken)
    {
        var course = await dbContext.Courses.FindAsync([request.CourseId], cancellationToken);
        if (course == null)
            throw new KeyNotFoundException($"Course '{request.CourseId}' not found.");

        if (!request.IsAdmin && course.InstructorId != request.RequesterId)
            throw new UnauthorizedAccessException("You are not authorized to archive this course.");

        course.Status = Domain.Catalog.CourseStatus.Archived;
        course.UpdatedAt = DateTime.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);

        if (cache is not null)
        {
            await cache.RemoveAsync(CacheKeys.CourseBySlug(course.Slug), cancellationToken);
        }

        return true;
    }
}

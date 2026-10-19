using Application.Common.Interfaces;
using Domain.Catalog;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Commands.CourseStatus;

public record SubmitCourseForReviewCommand(Guid CourseId, Guid InstructorId) : IRequest<bool>;

public class SubmitCourseForReviewCommandValidator : AbstractValidator<SubmitCourseForReviewCommand>
{
    public SubmitCourseForReviewCommandValidator()
    {
        RuleFor(x => x.CourseId).NotEmpty();
        RuleFor(x => x.InstructorId).NotEmpty();
    }
}

public class SubmitCourseForReviewCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<SubmitCourseForReviewCommand, bool>
{
    public async Task<bool> Handle(SubmitCourseForReviewCommand request, CancellationToken cancellationToken)
    {
        var course = await dbContext.Courses
            .Include(c => c.Sections).ThenInclude(s => s.Lessons)
            .FirstOrDefaultAsync(c => c.Id == request.CourseId, cancellationToken);
        if (course == null) return false;

        if (course.InstructorId != request.InstructorId)
        {
            throw new UnauthorizedAccessException("You are not authorized to submit this course.");
        }

        if (course.Status is not (Domain.Catalog.CourseStatus.Draft or Domain.Catalog.CourseStatus.PendingReview))
        {
            throw new InvalidOperationException("Only draft courses can be submitted for review.");
        }

        if (course.Sections.Count == 0 || course.Sections.All(s => s.Lessons.Count == 0))
        {
            throw new InvalidOperationException("Course must contain at least one section and one lesson before submission.");
        }

        course.Status = Domain.Catalog.CourseStatus.PendingReview;
        course.UpdatedAt = DateTime.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

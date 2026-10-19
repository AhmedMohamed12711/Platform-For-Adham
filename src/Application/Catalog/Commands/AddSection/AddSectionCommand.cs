using Application.Common.Interfaces;
using Domain.Catalog;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Commands.AddSection;

public record AddSectionCommand(
    Guid CourseId,
    Guid InstructorId,
    string Title,
    int Order
) : IRequest<Guid>;

public class AddSectionCommandValidator : AbstractValidator<AddSectionCommand>
{
    public AddSectionCommandValidator()
    {
        RuleFor(x => x.CourseId).NotEmpty();
        RuleFor(x => x.InstructorId).NotEmpty();
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Order).GreaterThanOrEqualTo(0);
    }
}

public class AddSectionCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<AddSectionCommand, Guid>
{
    public async Task<Guid> Handle(AddSectionCommand request, CancellationToken cancellationToken)
    {
        var course = await dbContext.Courses.FindAsync([request.CourseId], cancellationToken);
        if (course == null)
        {
            throw new KeyNotFoundException($"Course '{request.CourseId}' not found.");
        }

        if (course.InstructorId != request.InstructorId)
        {
            throw new UnauthorizedAccessException("You are not authorized to edit this course.");
        }

        var section = new Section
        {
            CourseId = request.CourseId,
            Title = request.Title,
            Order = request.Order
        };

        dbContext.Sections.Add(section);
        await dbContext.SaveChangesAsync(cancellationToken);

        return section.Id;
    }
}

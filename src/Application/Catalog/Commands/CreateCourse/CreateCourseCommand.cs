using Domain.Catalog;
using FluentValidation;
using MediatR;

namespace Application.Catalog.Commands.CreateCourse;

public record CreateCourseCommand(
    Guid InstructorId,
    string InstructorName,
    string Title,
    string Subtitle,
    string Description,
    Guid CategoryId,
    CourseLevel Level,
    decimal Price,
    decimal? DiscountPrice,
    List<Guid> SoftwareTagIds,
    string? ThumbnailUrl = null,
    string? PreviewVideoUrl = null
) : IRequest<Guid>;

public class CreateCourseCommandValidator : AbstractValidator<CreateCourseCommand>
{
    public CreateCourseCommandValidator()
    {
        RuleFor(x => x.InstructorId).NotEmpty();
        RuleFor(x => x.InstructorName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Title).NotEmpty().MaximumLength(300);
        RuleFor(x => x.Subtitle).NotEmpty().MaximumLength(500);
        RuleFor(x => x.Description).NotEmpty();
        RuleFor(x => x.CategoryId).NotEmpty();
        RuleFor(x => x.Price).GreaterThanOrEqualTo(0);
        RuleFor(x => x.DiscountPrice).GreaterThanOrEqualTo(0).When(x => x.DiscountPrice.HasValue);
    }
}

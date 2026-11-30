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
    string? PreviewVideoUrl = null,
    string? SceneImageUrl = null,
    string? SceneFileStorageKey = null,
    string? SceneFileName = null,
    long? SceneFileSizeBytes = null
) : IRequest<Guid>;

public class CreateCourseCommandValidator : AbstractValidator<CreateCourseCommand>
{
    private static readonly string[] AllowedSceneExtensions = [".zip", ".rar"];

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

        RuleFor(x => x.SceneImageUrl).MaximumLength(2000).When(x => x.SceneImageUrl != null);
        RuleFor(x => x.SceneFileStorageKey)
            .MaximumLength(500)
            .Must(HasAllowedSceneExtension)
            .WithMessage("Scene file must be a .zip or .rar archive.")
            .When(x => !string.IsNullOrWhiteSpace(x.SceneFileStorageKey));
        RuleFor(x => x.SceneFileName)
            .MaximumLength(260)
            .Must(HasAllowedSceneExtension)
            .WithMessage("Scene file name must have a .zip or .rar extension.")
            .When(x => !string.IsNullOrWhiteSpace(x.SceneFileName));
        RuleFor(x => x.SceneFileSizeBytes)
            .GreaterThan(0)
            .When(x => x.SceneFileSizeBytes.HasValue);
    }

    private static bool HasAllowedSceneExtension(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var ext = Path.GetExtension(value);
        return AllowedSceneExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }
}

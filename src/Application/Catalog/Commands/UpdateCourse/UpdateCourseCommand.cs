using Application.Common.Interfaces;
using Domain.Catalog;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Commands.UpdateCourse;

public record UpdateCourseCommand(
    Guid CourseId,
    Guid InstructorId,
    string? Title,
    string? Subtitle,
    string? Description,
    Guid? CategoryId,
    CourseLevel? Level,
    decimal? Price,
    decimal? DiscountPrice,
    List<Guid>? SoftwareTagIds,
    string? ThumbnailUrl,
    string? PreviewVideoUrl,
    string? SceneImageUrl = null,
    string? SceneFileStorageKey = null,
    string? SceneFileName = null,
    long? SceneFileSizeBytes = null
) : IRequest<bool>;

public class UpdateCourseCommandValidator : AbstractValidator<UpdateCourseCommand>
{
    private static readonly string[] AllowedSceneExtensions = [".zip", ".rar"];

    public UpdateCourseCommandValidator()
    {
        RuleFor(x => x.CourseId).NotEmpty();
        RuleFor(x => x.InstructorId).NotEmpty();
        RuleFor(x => x.Title).MaximumLength(300).When(x => x.Title != null);
        RuleFor(x => x.Subtitle).MaximumLength(500).When(x => x.Subtitle != null);
        RuleFor(x => x.Price).GreaterThanOrEqualTo(0).When(x => x.Price.HasValue);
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

public class UpdateCourseCommandHandler(ICatalogDbContext dbContext, ICacheService? cache = null)
    : IRequestHandler<UpdateCourseCommand, bool>
{
    public async Task<bool> Handle(UpdateCourseCommand request, CancellationToken cancellationToken)
    {
        var course = await dbContext.Courses
            .Include(c => c.SoftwareTags)
            .FirstOrDefaultAsync(c => c.Id == request.CourseId, cancellationToken);

        if (course == null)
            throw new KeyNotFoundException($"Course '{request.CourseId}' not found.");

        if (course.InstructorId != request.InstructorId)
            throw new UnauthorizedAccessException("You are not authorized to edit this course.");

        // Only update fields that are explicitly provided
        if (request.Title != null) course.Title = request.Title;
        if (request.Subtitle != null) course.Subtitle = request.Subtitle;
        if (request.Description != null) course.Description = request.Description;
        if (request.CategoryId.HasValue) course.CategoryId = request.CategoryId.Value;
        if (request.Level.HasValue) course.Level = request.Level.Value;
        if (request.Price.HasValue) course.Price = request.Price.Value;
        if (request.DiscountPrice.HasValue) course.DiscountPrice = request.DiscountPrice.Value;
        if (request.ThumbnailUrl != null) course.ThumbnailUrl = request.ThumbnailUrl;
        if (request.PreviewVideoUrl != null) course.PreviewVideoUrl = request.PreviewVideoUrl;
        if (request.SceneImageUrl != null) course.SceneImageUrl = request.SceneImageUrl;
        if (request.SceneFileStorageKey != null) course.SceneFileStorageKey = request.SceneFileStorageKey;
        if (request.SceneFileName != null) course.SceneFileName = request.SceneFileName;
        if (request.SceneFileSizeBytes.HasValue) course.SceneFileSizeBytes = request.SceneFileSizeBytes.Value;

        // Update software tags if provided
        if (request.SoftwareTagIds != null)
        {
            // Remove old tags
            var oldTags = course.SoftwareTags.ToList();
            foreach (var tag in oldTags)
                dbContext.CourseSoftwareTags.Remove(tag);

            // Add new tags
            foreach (var tagId in request.SoftwareTagIds.Distinct())
            {
                course.SoftwareTags.Add(new CourseSoftwareTag
                {
                    CourseId = course.Id,
                    SoftwareTagId = tagId
                });
            }
        }

        // Reset to draft if substantial edit on a published course
        if (course.Status == Domain.Catalog.CourseStatus.Published &&
            (request.Title != null || request.Description != null || request.Price.HasValue))
        {
            course.Status = Domain.Catalog.CourseStatus.Draft;
        }

        course.UpdatedAt = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        if (cache is not null)
        {
            await cache.RemoveAsync(CacheKeys.CourseBySlug(course.Slug), cancellationToken);
        }

        return true;
    }
}

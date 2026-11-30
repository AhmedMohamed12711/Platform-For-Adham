using System.Text.RegularExpressions;
using Application.Common.Interfaces;
using Domain.Catalog;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Commands.CreateCourse;

public class CreateCourseCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<CreateCourseCommand, Guid>
{
    public async Task<Guid> Handle(CreateCourseCommand request, CancellationToken cancellationToken)
    {
        var category = await dbContext.Categories.FindAsync([request.CategoryId], cancellationToken);
        if (category == null)
        {
            throw new KeyNotFoundException($"Category with Id '{request.CategoryId}' was not found.");
        }

        var baseSlug = GenerateSlug(request.Title);
        var slug = baseSlug;
        var counter = 1;

        while (await dbContext.Courses.AnyAsync(c => c.Slug == slug, cancellationToken))
        {
            slug = $"{baseSlug}-{counter++}";
        }

        var course = new Course
        {
            InstructorId = request.InstructorId,
            InstructorName = request.InstructorName,
            Title = request.Title,
            Slug = slug,
            Subtitle = request.Subtitle,
            Description = request.Description,
            CategoryId = request.CategoryId,
            Level = request.Level,
            Price = request.Price,
            DiscountPrice = request.DiscountPrice,
            Status = Domain.Catalog.CourseStatus.Draft,
            ThumbnailUrl = request.ThumbnailUrl,
            PreviewVideoUrl = request.PreviewVideoUrl,
            SceneImageUrl = request.SceneImageUrl,
            SceneFileStorageKey = request.SceneFileStorageKey,
            SceneFileName = request.SceneFileName,
            SceneFileSizeBytes = request.SceneFileSizeBytes,
            CreatedAt = DateTime.UtcNow
        };

        if (request.SoftwareTagIds != null && request.SoftwareTagIds.Count != 0)
        {
            foreach (var tagId in request.SoftwareTagIds.Distinct())
            {
                course.SoftwareTags.Add(new CourseSoftwareTag
                {
                    CourseId = course.Id,
                    SoftwareTagId = tagId
                });
            }
        }

        dbContext.Courses.Add(course);
        await dbContext.SaveChangesAsync(cancellationToken);

        return course.Id;
    }

    private static string GenerateSlug(string text)
    {
        var str = text.ToLowerInvariant().Trim();
        str = Regex.Replace(str, @"[^a-z0-9\s-]", "");
        str = Regex.Replace(str, @"\s+", " ").Trim();
        str = Regex.Replace(str, @"\s", "-");
        return string.IsNullOrWhiteSpace(str) ? Guid.NewGuid().ToString()[..8] : str;
    }
}

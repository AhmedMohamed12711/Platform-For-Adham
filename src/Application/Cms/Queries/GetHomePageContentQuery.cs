using Application.Common.Interfaces;
using Domain.Catalog;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Cms.Queries;

public record GetHomePageContentQuery : IRequest<HomePageContentDto>;

public record HomePageContentDto(
    HeroBannerDto Hero,
    AnnouncementDto? Announcement,
    List<CategoryDto> FeaturedCategories,
    List<CourseCardDto> FeaturedCourses,
    PlatformMetricsDto Statistics);

public record HeroBannerDto(
    string MainTitle,
    string Subtitle,
    string PrimaryCtaText,
    string PrimaryCtaLink,
    string? BackgroundUrl);

public record AnnouncementDto(string Text, string? Link);

public record CategoryDto(Guid Id, string Name, string Slug, int DisplayOrder);

public record CourseCardDto(
    Guid Id,
    string Title,
    string Slug,
    string InstructorName,
    string CategoryName,
    decimal Price,
    decimal? DiscountPrice,
    double AverageRating,
    int TotalReviews,
    string? ThumbnailUrl);

public record PlatformMetricsDto(
    int TotalStudents,
    int TotalCourses,
    int TotalEnrollments,
    int TotalInstructors);

public class GetHomePageContentQueryHandler(
    ICatalogDbContext catalogDb,
    ILearningDbContext learningDb,
    IIdentityDbContext identityDb,
    ICmsDbContext cmsDb)
    : IRequestHandler<GetHomePageContentQuery, HomePageContentDto>
{
    public async Task<HomePageContentDto> Handle(GetHomePageContentQuery request, CancellationToken cancellationToken)
    {
        // 1. Load CMS content (or use defaults)
        var cmsContent = await cmsDb.HomePageContents
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);

        var hero = new HeroBannerDto(
            MainTitle: cmsContent?.HeroTitle ?? "Master 3D & Architectural Visualization",
            Subtitle: cmsContent?.HeroSubtitle ?? "Learn 3ds Max, V-Ray, Corona Renderer, and Unreal Engine 5 from industry experts.",
            PrimaryCtaText: cmsContent?.HeroCtaText ?? "Explore Courses",
            PrimaryCtaLink: cmsContent?.HeroCtaLink ?? "/courses",
            BackgroundUrl: cmsContent?.HeroBackgroundUrl
        );

        AnnouncementDto? announcement = null;
        if (cmsContent?.ShowAnnouncement == true && !string.IsNullOrEmpty(cmsContent.AnnouncementText))
        {
            announcement = new AnnouncementDto(cmsContent.AnnouncementText, cmsContent.AnnouncementLink);
        }

        // 2. Featured categories
        var categories = await catalogDb.Categories
            .AsNoTracking()
            .OrderBy(c => c.DisplayOrder)
            .Select(c => new CategoryDto(c.Id, c.Name, c.Slug, c.DisplayOrder))
            .ToListAsync(cancellationToken);

        // 3. Featured published courses
        var courses = await catalogDb.Courses
            .AsNoTracking()
            .Include(c => c.Category)
            .Where(c => c.Status == CourseStatus.Published)
            .OrderByDescending(c => c.AverageRating)
            .Take(8)
            .Select(c => new CourseCardDto(
                c.Id, c.Title, c.Slug, c.InstructorName,
                c.Category != null ? c.Category.Name : "3D",
                c.Price, c.DiscountPrice, c.AverageRating,
                c.TotalReviews, c.ThumbnailUrl
            ))
            .ToListAsync(cancellationToken);

        // 4. Platform statistics
        int totalStudents = await identityDb.Users.CountAsync(cancellationToken);
        int totalCourses = await catalogDb.Courses.CountAsync(c => c.Status == CourseStatus.Published, cancellationToken);
        int totalEnrollments = await learningDb.Enrollments.CountAsync(cancellationToken);

        var metrics = new PlatformMetricsDto(
            TotalStudents: totalStudents,
            TotalCourses: totalCourses,
            TotalEnrollments: totalEnrollments,
            TotalInstructors: await catalogDb.Courses
                .Select(c => c.InstructorId).Distinct().CountAsync(cancellationToken)
        );

        return new HomePageContentDto(hero, announcement, categories, courses, metrics);
    }
}

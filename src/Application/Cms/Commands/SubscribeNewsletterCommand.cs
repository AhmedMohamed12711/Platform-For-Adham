using Application.Common.Interfaces;
using Domain.Cms;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Cms.Commands;

// ─── Update Home Page Content (Admin) ──────────────────────────────────────────

public record UpdateHomePageCommand(
    string? HeroTitle,
    string? HeroSubtitle,
    string? HeroCtaText,
    string? HeroCtaLink,
    string? HeroBackgroundUrl,
    string? AnnouncementText,
    string? AnnouncementLink,
    bool? ShowAnnouncement,
    string? FeaturedCourseIds,
    string? TestimonialsJson
) : IRequest<HomePageContentResultDto>;

public record HomePageContentResultDto(
    Guid Id,
    string HeroTitle,
    string HeroSubtitle,
    string HeroCtaText,
    string HeroCtaLink,
    string? HeroBackgroundUrl,
    string? AnnouncementText,
    bool ShowAnnouncement,
    DateTime UpdatedAt);

public class UpdateHomePageCommandHandler(ICmsDbContext cmsDb)
    : IRequestHandler<UpdateHomePageCommand, HomePageContentResultDto>
{
    public async Task<HomePageContentResultDto> Handle(UpdateHomePageCommand request, CancellationToken cancellationToken)
    {
        // Get or create the single home page content record
        var content = await cmsDb.HomePageContents.FirstOrDefaultAsync(cancellationToken);

        if (content == null)
        {
            content = new HomePageContent();
            cmsDb.HomePageContents.Add(content);
        }

        // Partial update — only update non-null fields
        if (request.HeroTitle != null) content.HeroTitle = request.HeroTitle;
        if (request.HeroSubtitle != null) content.HeroSubtitle = request.HeroSubtitle;
        if (request.HeroCtaText != null) content.HeroCtaText = request.HeroCtaText;
        if (request.HeroCtaLink != null) content.HeroCtaLink = request.HeroCtaLink;
        if (request.HeroBackgroundUrl != null) content.HeroBackgroundUrl = request.HeroBackgroundUrl;
        if (request.AnnouncementText != null) content.AnnouncementText = request.AnnouncementText;
        if (request.AnnouncementLink != null) content.AnnouncementLink = request.AnnouncementLink;
        if (request.ShowAnnouncement.HasValue) content.ShowAnnouncement = request.ShowAnnouncement.Value;
        if (request.FeaturedCourseIds != null) content.FeaturedCourseIds = request.FeaturedCourseIds;
        if (request.TestimonialsJson != null) content.TestimonialsJson = request.TestimonialsJson;

        content.UpdatedAt = DateTime.UtcNow;

        await cmsDb.SaveChangesAsync(cancellationToken);

        return new HomePageContentResultDto(
            content.Id, content.HeroTitle, content.HeroSubtitle,
            content.HeroCtaText, content.HeroCtaLink, content.HeroBackgroundUrl,
            content.AnnouncementText, content.ShowAnnouncement, content.UpdatedAt);
    }
}

// ─── Newsletter (Persisted) ────────────────────────────────────────────────────

public record SubscribeNewsletterCommand(string Email) : IRequest<NewsletterSubscriptionResultDto>;

public record NewsletterSubscriptionResultDto(string Email, bool Succeeded, string Message);

public class SubscribeNewsletterCommandHandler(ICmsDbContext cmsDb)
    : IRequestHandler<SubscribeNewsletterCommand, NewsletterSubscriptionResultDto>
{
    public async Task<NewsletterSubscriptionResultDto> Handle(SubscribeNewsletterCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || !request.Email.Contains('@'))
        {
            return new NewsletterSubscriptionResultDto(request.Email, false, "Please enter a valid email address.");
        }

        // Check for duplicate
        var existing = await cmsDb.NewsletterSubscriptions
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Email == request.Email, cancellationToken);

        if (existing != null)
        {
            return new NewsletterSubscriptionResultDto(request.Email, true, "You are already subscribed!");
        }

        cmsDb.NewsletterSubscriptions.Add(new NewsletterSubscription
        {
            Email = request.Email,
            SubscribedAt = DateTime.UtcNow,
            IsActive = true
        });

        await cmsDb.SaveChangesAsync(cancellationToken);

        return new NewsletterSubscriptionResultDto(request.Email, true, "Thank you for subscribing to our 3D ArchViz newsletter!");
    }
}

namespace Domain.Cms;

/// <summary>
/// Stores CMS home page content as JSON sections.
/// Only one active record — admin updates via PUT.
/// </summary>
public class HomePageContent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string HeroTitle { get; set; } = "Master 3D & Architectural Visualization";
    public string HeroSubtitle { get; set; } = "Learn 3ds Max, V-Ray, Corona Renderer, and Unreal Engine 5 from industry experts.";
    public string HeroCtaText { get; set; } = "Explore Courses";
    public string HeroCtaLink { get; set; } = "/courses";
    public string? HeroBackgroundUrl { get; set; }

    public string? AnnouncementText { get; set; }
    public string? AnnouncementLink { get; set; }
    public bool ShowAnnouncement { get; set; }

    /// <summary>Comma-separated featured course IDs.</summary>
    public string? FeaturedCourseIds { get; set; }

    /// <summary>JSON array of testimonials [{name, role, text, avatarUrl}].</summary>
    public string? TestimonialsJson { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? UpdatedBy { get; set; }
}

/// <summary>Newsletter subscription — persisted to DB.</summary>
public class NewsletterSubscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = string.Empty;
    public DateTime SubscribedAt { get; set; } = DateTime.UtcNow;
    public bool IsActive { get; set; } = true;
}

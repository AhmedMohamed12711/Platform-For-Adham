namespace Domain.Catalog;

public class Course
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    public Guid InstructorId { get; set; }
    public string InstructorName { get; set; } = string.Empty;

    public Guid CategoryId { get; set; }
    public Category Category { get; set; } = null!;

    public CourseLevel Level { get; set; } = CourseLevel.AllLevels;
    public decimal Price { get; set; }
    public decimal? DiscountPrice { get; set; }
    public CourseStatus Status { get; set; } = CourseStatus.Draft;
    public int DurationMinutes { get; set; }
    public bool IsLifetimeAccess { get; set; } = true;
    public string? ThumbnailUrl { get; set; }
    public string? PreviewVideoUrl { get; set; }

    public double AverageRating { get; set; }
    public int TotalReviews { get; set; }
    public int EnrolledStudentsCount { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public ICollection<CourseSoftwareTag> SoftwareTags { get; set; } = new List<CourseSoftwareTag>();
    public ICollection<Section> Sections { get; set; } = new List<Section>();
    public ICollection<Review> Reviews { get; set; } = new List<Review>();
}

namespace Domain.Catalog;

public class Lesson
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SectionId { get; set; }
    public Section Section { get; set; } = null!;

    public string Title { get; set; } = string.Empty;
    public string? VideoUrl { get; set; }
    public int DurationMinutes { get; set; }
    public bool IsPreview { get; set; }
    public int Order { get; set; }
    public LessonType Type { get; set; } = LessonType.Video;
    public string? ContentText { get; set; }

    public ICollection<LessonAsset> Assets { get; set; } = new List<LessonAsset>();
}

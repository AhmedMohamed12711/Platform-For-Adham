namespace Domain.Catalog;

public class SoftwareTag
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string? IconUrl { get; set; }

    public ICollection<CourseSoftwareTag> CourseSoftwareTags { get; set; } = new List<CourseSoftwareTag>();
}

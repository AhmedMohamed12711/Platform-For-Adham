namespace Domain.Catalog;

public class CourseSoftwareTag
{
    public Guid CourseId { get; set; }
    public Course Course { get; set; } = null!;

    public Guid SoftwareTagId { get; set; }
    public SoftwareTag SoftwareTag { get; set; } = null!;
}

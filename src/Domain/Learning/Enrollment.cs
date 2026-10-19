using Domain.Payments;

namespace Domain.Learning;

public class Enrollment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid StudentId { get; set; }
    public Guid CourseId { get; set; }
    public string CourseTitle { get; set; } = string.Empty;
    public string CourseSlug { get; set; } = string.Empty;

    public Guid? OrderId { get; set; }
    public EnrollmentSource Source { get; set; } = EnrollmentSource.Purchase;

    public DateTime GrantedAt { get; set; } = DateTime.UtcNow;
    public DateTime EnrolledAt { get => GrantedAt; set => GrantedAt = value; }
    public DateTime? LastAccessedAt { get; set; }
    public DateTime? ExpiresAt { get; set; } // null = lifetime
    public bool IsRevoked { get; set; }

    public bool IsActive => !IsRevoked && (ExpiresAt == null || ExpiresAt > DateTime.UtcNow);
}

namespace Domain.Learning;

public class Certificate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string VerificationCode { get; set; } = string.Empty; // e.g. CERT-3D-XXXXXX
    public Guid EnrollmentId { get; set; }
    public Guid StudentId { get; set; }
    public string StudentName { get; set; } = string.Empty;
    public Guid CourseId { get; set; }
    public string CourseTitle { get; set; } = string.Empty;
    public DateTime IssuedAt { get; set; } = DateTime.UtcNow;
    public string PdfUrl { get; set; } = string.Empty;
}

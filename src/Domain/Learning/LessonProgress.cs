namespace Domain.Learning;

public class LessonProgress
{
    public Guid Id { get; set; } = Guid.NewGuid();

    // References Enrollment by composite (StudentId + CourseId)
    public Guid EnrollmentId { get; set; }
    public Guid StudentId { get; set; }
    public Guid CourseId { get; set; }
    public Guid LessonId { get; set; }

    public int WatchedSeconds { get; set; }
    public bool Completed { get; set; }
    public bool IsCompleted { get => Completed; set => Completed = value; }
    public DateTime? CompletedAt { get; set; }
    public DateTime LastHeartbeatAt { get; set; } = DateTime.UtcNow;
    public DateTime LastWatchedAt { get => LastHeartbeatAt; set => LastHeartbeatAt = value; }
}

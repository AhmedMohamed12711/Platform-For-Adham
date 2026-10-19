namespace Domain.Quizzes;

public class Quiz
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CourseId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int PassingScorePercentage { get; set; } = 70;
    public int MaxAttempts { get; set; } = 3;
    public List<QuizQuestion> Questions { get; set; } = new();
}

public class QuizQuestion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid QuizId { get; set; }
    public string QuestionText { get; set; } = string.Empty;
    public List<QuizOption> Options { get; set; } = new();
    public int CorrectOptionIndex { get; set; }
}

public class QuizOption
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string OptionText { get; set; } = string.Empty;
}

public class QuizAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid QuizId { get; set; }
    public Guid StudentId { get; set; }
    public int ScorePercentage { get; set; }
    public bool Passed { get; set; }
    public DateTime AttemptedAt { get; set; } = DateTime.UtcNow;
    public string AnswersJson { get; set; } = string.Empty;
}

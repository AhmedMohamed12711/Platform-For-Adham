namespace Domain.Catalog;

public enum CourseLevel
{
    AllLevels = 0,
    Beginner = 1,
    Intermediate = 2,
    Advanced = 3
}

public enum CourseStatus
{
    Draft = 0,
    PendingReview = 1,
    Published = 2,
    Archived = 3
}

public enum LessonType
{
    Video = 0,
    Article = 1
}

public enum ReviewModerationStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2
}

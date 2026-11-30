using Domain.Catalog;

namespace Application.Catalog.DTOs;

public record CategoryDto(
    Guid Id,
    string Name,
    string Slug,
    string? Description,
    int DisplayOrder
);

public record SoftwareTagDto(
    Guid Id,
    string Name,
    string Slug,
    string? IconUrl
);

public record LessonAssetDto(
    Guid Id,
    string FileName,
    long SizeBytes,
    bool AllowedDownload
);

public record LessonDto(
    Guid Id,
    Guid SectionId,
    string Title,
    string? VideoUrl,
    int DurationMinutes,
    bool IsPreview,
    int Order,
    LessonType Type,
    string? ContentText,
    IReadOnlyList<LessonAssetDto> Assets
);

public record SectionDto(
    Guid Id,
    Guid CourseId,
    string Title,
    int Order,
    IReadOnlyList<LessonDto> Lessons
);

public record ReviewDto(
    Guid Id,
    Guid CourseId,
    Guid StudentId,
    string StudentName,
    int Rating,
    string Comment,
    DateTime CreatedAt
);

public record CourseSummaryDto(
    Guid Id,
    string Title,
    string Slug,
    string Subtitle,
    Guid InstructorId,
    string InstructorName,
    Guid CategoryId,
    string CategoryName,
    CourseLevel Level,
    decimal Price,
    decimal? DiscountPrice,
    CourseStatus Status,
    int DurationMinutes,
    string? ThumbnailUrl,
    string? SceneImageUrl,
    bool HasSceneFile,
    double AverageRating,
    int TotalReviews,
    int EnrolledStudentsCount,
    IReadOnlyList<SoftwareTagDto> SoftwareTags
);

public record CourseDetailsDto(
    Guid Id,
    string Title,
    string Slug,
    string Subtitle,
    string Description,
    Guid InstructorId,
    string InstructorName,
    Guid CategoryId,
    string CategoryName,
    CourseLevel Level,
    decimal Price,
    decimal? DiscountPrice,
    CourseStatus Status,
    int DurationMinutes,
    bool IsLifetimeAccess,
    string? ThumbnailUrl,
    string? PreviewVideoUrl,
    string? SceneImageUrl,
    string? SceneFileName,
    long? SceneFileSizeBytes,
    bool HasSceneFile,
    double AverageRating,
    int TotalReviews,
    int EnrolledStudentsCount,
    IReadOnlyList<SoftwareTagDto> SoftwareTags,
    IReadOnlyList<SectionDto> Sections,
    IReadOnlyList<ReviewDto> Reviews
);

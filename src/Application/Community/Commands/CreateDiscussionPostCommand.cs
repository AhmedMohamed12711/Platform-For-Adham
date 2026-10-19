using Application.Common.Interfaces;
using Domain.Community;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Community.Commands;

public record CreateDiscussionPostCommand(
    Guid AuthorId,
    string AuthorName,
    string AuthorRole,
    Guid CourseId,
    Guid? LessonId,
    string Title,
    string Content) : IRequest<DiscussionPostDto>;

public record DiscussionPostDto(
    Guid Id,
    Guid CourseId,
    Guid? LessonId,
    Guid AuthorId,
    string AuthorName,
    string AuthorRole,
    string Title,
    string Content,
    DateTime CreatedAt,
    bool IsPinned,
    bool IsResolved,
    List<DiscussionReplyDto> Replies);

public record DiscussionReplyDto(
    Guid Id,
    Guid PostId,
    Guid AuthorId,
    string AuthorName,
    string AuthorRole,
    string Content,
    DateTime CreatedAt,
    bool IsInstructorAnswer);

public class CreateDiscussionPostCommandHandler(
    ILearningDbContext learningDb,
    ICatalogDbContext catalogDb) : IRequestHandler<CreateDiscussionPostCommand, DiscussionPostDto>
{
    public async Task<DiscussionPostDto> Handle(CreateDiscussionPostCommand request, CancellationToken cancellationToken)
    {
        // 1. Verify access: must be enrolled student or course instructor
        var isEnrolled = await learningDb.Enrollments
            .AsNoTracking()
            .AnyAsync(e => e.StudentId == request.AuthorId && e.CourseId == request.CourseId, cancellationToken);

        var isInstructor = await catalogDb.Courses
            .AsNoTracking()
            .AnyAsync(c => c.Id == request.CourseId && c.InstructorId == request.AuthorId, cancellationToken);

        if (!isEnrolled && !isInstructor && request.AuthorRole != "Admin")
        {
            throw new UnauthorizedAccessException("Only enrolled students and course instructors can participate in discussions.");
        }

        var post = new DiscussionPost
        {
            Id = Guid.NewGuid(),
            CourseId = request.CourseId,
            LessonId = request.LessonId,
            AuthorId = request.AuthorId,
            AuthorName = request.AuthorName,
            AuthorRole = request.AuthorRole,
            Title = request.Title,
            Content = request.Content,
            CreatedAt = DateTime.UtcNow
        };

        learningDb.DiscussionPosts.Add(post);
        await learningDb.SaveChangesAsync(cancellationToken);

        return new DiscussionPostDto(
            post.Id,
            post.CourseId,
            post.LessonId,
            post.AuthorId,
            post.AuthorName,
            post.AuthorRole,
            post.Title,
            post.Content,
            post.CreatedAt,
            post.IsPinned,
            post.IsResolved,
            new List<DiscussionReplyDto>()
        );
    }
}

using Application.Common.Interfaces;
using Domain.Community;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Community.Commands;

public record AddDiscussionReplyCommand(
    Guid AuthorId,
    string AuthorName,
    string AuthorRole,
    Guid PostId,
    string Content) : IRequest<DiscussionReplyDto>;

public class AddDiscussionReplyCommandHandler(
    ILearningDbContext learningDb,
    ICatalogDbContext catalogDb) : IRequestHandler<AddDiscussionReplyCommand, DiscussionReplyDto>
{
    public async Task<DiscussionReplyDto> Handle(AddDiscussionReplyCommand request, CancellationToken cancellationToken)
    {
        var post = await learningDb.DiscussionPosts
            .Include(p => p.Replies)
            .FirstOrDefaultAsync(p => p.Id == request.PostId, cancellationToken);

        if (post == null)
        {
            throw new KeyNotFoundException("Discussion post not found.");
        }

        // Check if author is the course instructor
        var isInstructor = await catalogDb.Courses
            .AsNoTracking()
            .AnyAsync(c => c.Id == post.CourseId && c.InstructorId == request.AuthorId, cancellationToken);

        var reply = new DiscussionReply
        {
            Id = Guid.NewGuid(),
            PostId = post.Id,
            AuthorId = request.AuthorId,
            AuthorName = request.AuthorName,
            AuthorRole = request.AuthorRole,
            Content = request.Content,
            CreatedAt = DateTime.UtcNow,
            IsInstructorAnswer = isInstructor
        };

        learningDb.DiscussionReplies.Add(reply);

        if (isInstructor)
        {
            post.IsResolved = true;
        }

        await learningDb.SaveChangesAsync(cancellationToken);

        return new DiscussionReplyDto(
            reply.Id,
            reply.PostId,
            reply.AuthorId,
            reply.AuthorName,
            reply.AuthorRole,
            reply.Content,
            reply.CreatedAt,
            reply.IsInstructorAnswer
        );
    }
}

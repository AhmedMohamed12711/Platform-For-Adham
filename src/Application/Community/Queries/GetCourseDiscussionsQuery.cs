using Application.Community.Commands;
using Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Community.Queries;

public record GetCourseDiscussionsQuery(Guid CourseId, Guid? LessonId = null) : IRequest<List<DiscussionPostDto>>;

public class GetCourseDiscussionsQueryHandler(ILearningDbContext learningDb)
    : IRequestHandler<GetCourseDiscussionsQuery, List<DiscussionPostDto>>
{
    public async Task<List<DiscussionPostDto>> Handle(GetCourseDiscussionsQuery request, CancellationToken cancellationToken)
    {
        var query = learningDb.DiscussionPosts
            .AsNoTracking()
            .Include(p => p.Replies)
            .Where(p => p.CourseId == request.CourseId);

        if (request.LessonId.HasValue)
        {
            query = query.Where(p => p.LessonId == request.LessonId);
        }

        var posts = await query
            .OrderByDescending(p => p.IsPinned)
            .ThenByDescending(p => p.CreatedAt)
            .Select(p => new DiscussionPostDto(
                p.Id,
                p.CourseId,
                p.LessonId,
                p.AuthorId,
                p.AuthorName,
                p.AuthorRole,
                p.Title,
                p.Content,
                p.CreatedAt,
                p.IsPinned,
                p.IsResolved,
                p.Replies.Select(r => new DiscussionReplyDto(
                    r.Id,
                    r.PostId,
                    r.AuthorId,
                    r.AuthorName,
                    r.AuthorRole,
                    r.Content,
                    r.CreatedAt,
                    r.IsInstructorAnswer
                )).OrderBy(r => r.CreatedAt).ToList()
            ))
            .ToListAsync(cancellationToken);

        return posts;
    }
}

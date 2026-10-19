using Application.Common.Interfaces;
using Application.Community.Commands;
using Application.Community.Queries;
using Domain.Catalog;
using Domain.Learning;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Tests;

public class CommunityTests
{
    private static readonly Guid Student1    = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Instructor1 = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
    private static readonly Guid Course1     = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private ServiceProvider BuildServiceProvider(string dbName)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddConsole());

        services.AddDbContext<CatalogDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddDbContext<LearningDbContext>(o => o.UseInMemoryDatabase(dbName));

        services.AddScoped<ICatalogDbContext>(p => p.GetRequiredService<CatalogDbContext>());
        services.AddScoped<ILearningDbContext>(p => p.GetRequiredService<LearningDbContext>());

        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task CreatePostAndAddReply_EnrolledStudent_ShouldSucceed()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        // Seed data
        using (var scope = sp.CreateScope())
        {
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

            lDb.Enrollments.Add(new Enrollment { StudentId = Student1, CourseId = Course1 });
            cDb.Courses.Add(new Course { Id = Course1, InstructorId = Instructor1, Title = "Unreal Engine 5 ArchViz" });

            await lDb.SaveChangesAsync();
            await cDb.SaveChangesAsync();
        }

        Guid postId;

        // 1. Create Post
        using (var scope = sp.CreateScope())
        {
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var handler = new CreateDiscussionPostCommandHandler(lDb, cDb);

            var post = await handler.Handle(new CreateDiscussionPostCommand(
                Student1, "Ahmed", "Student", Course1, null, "How to setup Lumen?", "Lumen is noisy in interior scenes."
            ), CancellationToken.None);

            Assert.NotEqual(Guid.Empty, post.Id);
            Assert.Equal("How to setup Lumen?", post.Title);
            postId = post.Id;
        }

        // 2. Instructor Replies
        using (var scope = sp.CreateScope())
        {
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var replyHandler = new AddDiscussionReplyCommandHandler(lDb, cDb);

            var reply = await replyHandler.Handle(new AddDiscussionReplyCommand(
                Instructor1, "Instructor John", "Instructor", postId, "Increase Final Gather bounce samples in PostProcessVolume."
            ), CancellationToken.None);

            Assert.True(reply.IsInstructorAnswer);
            Assert.Equal("Instructor John", reply.AuthorName);
        }

        // 3. Query Discussions
        using (var scope = sp.CreateScope())
        {
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var queryHandler = new GetCourseDiscussionsQueryHandler(lDb);

            var posts = await queryHandler.Handle(new GetCourseDiscussionsQuery(Course1), CancellationToken.None);

            Assert.Single(posts);
            Assert.True(posts[0].IsResolved); // Resolved by instructor answer
            Assert.Single(posts[0].Replies);
            Assert.True(posts[0].Replies[0].IsInstructorAnswer);
        }
    }
}

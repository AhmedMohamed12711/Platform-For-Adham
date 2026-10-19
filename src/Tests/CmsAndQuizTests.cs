using Application.Cms.Commands;
using Application.Cms.Queries;
using Application.Common.Interfaces;
using Application.Quizzes.Commands;
using Domain.Catalog;
using Domain.Learning;
using Domain.Quizzes;
using Infrastructure.Identity;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Tests;

public class CmsAndQuizTests
{
    private static readonly Guid Student1 = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Course1  = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Instructor1 = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    private ServiceProvider BuildServiceProvider(string dbName)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddConsole());

        services.AddDbContext<CatalogDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddDbContext<PaymentsDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddDbContext<LearningDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddDbContext<IdentityDbContext>(o => o.UseInMemoryDatabase(dbName));

        services.AddScoped<ICatalogDbContext>(p => p.GetRequiredService<CatalogDbContext>());
        services.AddScoped<IPaymentsDbContext>(p => p.GetRequiredService<PaymentsDbContext>());
        services.AddScoped<ILearningDbContext>(p => p.GetRequiredService<LearningDbContext>());
        services.AddScoped<IIdentityDbContext>(p => p.GetRequiredService<IdentityDbContext>());
        services.AddScoped<ICmsDbContext>(p => p.GetRequiredService<IdentityDbContext>());

        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task GetHomePageContent_ShouldReturnHeroAndMetrics()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using var scope = sp.CreateScope();
        var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var iDb = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();
        var cmsDb = scope.ServiceProvider.GetRequiredService<ICmsDbContext>();

        var handler = new GetHomePageContentQueryHandler(cDb, lDb, iDb, cmsDb);
        var content = await handler.Handle(new GetHomePageContentQuery(), CancellationToken.None);

        Assert.NotNull(content.Hero);
        Assert.Contains("Master 3D", content.Hero.MainTitle);
        Assert.NotNull(content.Statistics);
    }

    [Fact]
    public async Task SubscribeNewsletter_ValidEmail_ShouldReturnSuccess()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        using var scope = sp.CreateScope();
        var cmsDb = scope.ServiceProvider.GetRequiredService<ICmsDbContext>();

        var handler = new SubscribeNewsletterCommandHandler(cmsDb);
        var result = await handler.Handle(new SubscribeNewsletterCommand("student@3d.com"), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("student@3d.com", result.Email);
    }

    [Fact]
    public async Task CreateQuizAndSubmitAttempt_ShouldGradeCorrectly()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        // Seed Enrollment
        using (var scope = sp.CreateScope())
        {
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            cDb.Courses.Add(new Course
            {
                Id = Course1,
                Title = "Published Course",
                Slug = "published-course",
                InstructorId = Instructor1,
                InstructorName = "Instructor",
                Status = CourseStatus.Published
            });
            lDb.Enrollments.Add(new Enrollment { StudentId = Student1, CourseId = Course1 });
            await cDb.SaveChangesAsync();
            await lDb.SaveChangesAsync();
        }

        Guid quizId;
        Guid q1Id;

        // 1. Create Quiz
        using (var scope = sp.CreateScope())
        {
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var createHandler = new CreateQuizCommandHandler(lDb, cDb);

            var quizDto = await createHandler.Handle(new CreateQuizCommand(
                Instructor1,
                Course1,
                "V-Ray Lighting Quiz",
                "Test lighting fundamentals",
                PassingScorePercentage: 70,
                MaxAttempts: 3,
                Questions: new List<QuizQuestionDto>
                {
                    new("What is V-Ray Sun?", new List<string> { "Light source", "Texture", "Camera" }, CorrectOptionIndex: 0)
                }
            ), CancellationToken.None);

            quizId = quizDto.Id;
            var createdQuiz = await lDb.Quizzes.Include(q => q.Questions).FirstAsync();
            q1Id = createdQuiz.Questions.First().Id;
        }

        // 2. Submit Attempt
        using (var scope = sp.CreateScope())
        {
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var submitHandler = new SubmitQuizAttemptCommandHandler(lDb);

            var answers = new Dictionary<Guid, int> { { q1Id, 0 } }; // Correct answer
            var result = await submitHandler.Handle(new SubmitQuizAttemptCommand(Student1, quizId, answers), CancellationToken.None);

            Assert.Equal(100, result.ScorePercentage);
            Assert.True(result.Passed);
            Assert.Equal(1, result.CorrectAnswersCount);
        }
    }
}

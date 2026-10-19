using Application.Common.Interfaces;
using Application.Learning.Commands.Downloads;
using Application.Learning.Commands.Progress;
using Application.Learning.Queries.Playback;
using Application.Learning.Queries.Progress;
using Domain.Catalog;
using Domain.Learning;
using Infrastructure.Persistence;
using Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Tests;

public class LearningTests
{
    private static readonly Guid Student1 = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Student2 = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Course1  = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Instructor1 = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid Section1 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Lesson1  = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid Lesson2  = Guid.Parse("11111111-0000-0000-0000-000000000002");

    private ServiceProvider BuildServiceProvider(string dbName)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddConsole());
        services.AddDbContext<LearningDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddDbContext<PaymentsDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddDbContext<CatalogDbContext>(o => o.UseInMemoryDatabase(dbName));

        services.AddScoped<ILearningDbContext>(p => p.GetRequiredService<LearningDbContext>());
        services.AddScoped<ILearningProgressDbContext>(p => p.GetRequiredService<LearningDbContext>());
        services.AddScoped<IPaymentsDbContext>(p => p.GetRequiredService<PaymentsDbContext>());
        services.AddScoped<ICatalogDbContext>(p => p.GetRequiredService<CatalogDbContext>());

        services.AddSingleton<IFileStorage, MockFileStorage>();
        services.AddScoped<IDownloadTokenCache, DbDownloadTokenCache>();

        return services.BuildServiceProvider();
    }

    private static async Task SeedEnrollment(IServiceProvider sp, Guid studentId, Guid courseId)
    {
        using var scope = sp.CreateScope();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var db = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        if (!await catalogDb.Courses.AnyAsync(c => c.Id == courseId))
        {
            catalogDb.Courses.Add(new Course
            {
                Id = courseId,
                Title = "Published Course",
                Slug = "published-course",
                InstructorId = Instructor1,
                InstructorName = "Instructor",
                Status = CourseStatus.Published,
                Sections = new List<Section>
                {
                    new()
                    {
                        Id = Section1,
                        Title = "Section 1",
                        Order = 1,
                        Lessons = new List<Lesson>
                        {
                            new() { Id = Lesson1, Title = "Lesson 1", Order = 1, VideoUrl = $"courses/{courseId}/lessons/{Lesson1}.mp4" },
                            new() { Id = Lesson2, Title = "Lesson 2", Order = 2, VideoUrl = $"courses/{courseId}/lessons/{Lesson2}.mp4" }
                        }
                    }
                }
            });
            await catalogDb.SaveChangesAsync();
        }

        db.Enrollments.Add(new Enrollment
        {
            StudentId = studentId,
            CourseId = courseId,
            EnrolledAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    // ─── Test 1: Record Lesson Progress ──────────────────────────────────────

    [Fact]
    public async Task RecordProgress_EnrolledStudent_ShouldSaveProgressAndCalculatePercentage()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedEnrollment(sp, Student1, Course1);

        using var scope = sp.CreateScope();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var progressDb = scope.ServiceProvider.GetRequiredService<ILearningProgressDbContext>();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var handler = new RecordLessonProgressCommandHandler(learningDb, progressDb, catalogDb);

        // Record 1st lesson progress
        var result1 = await handler.Handle(
            new RecordLessonProgressCommand(Student1, Course1, Lesson1, 120, MarkAsCompleted: true),
            CancellationToken.None);

        Assert.Equal(Lesson1, result1.LessonId);
        Assert.Equal(120, result1.WatchedSeconds);
        Assert.True(result1.IsCompleted);
        Assert.Equal(50.0, result1.CourseCompletionPercentage);

        // Record 2nd lesson progress
        var result2 = await handler.Handle(
            new RecordLessonProgressCommand(Student1, Course1, Lesson2, 300, MarkAsCompleted: false),
            CancellationToken.None);

        Assert.Equal(Lesson2, result2.LessonId);
        Assert.False(result2.IsCompleted);
        Assert.Equal(50.0, result2.CourseCompletionPercentage); // 1 of 2 completed
    }

    [Fact]
    public async Task RecordProgress_NotEnrolled_ShouldThrowException()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedEnrollment(sp, Student1, Course1);

        using var scope = sp.CreateScope();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var progressDb = scope.ServiceProvider.GetRequiredService<ILearningProgressDbContext>();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var handler = new RecordLessonProgressCommandHandler(learningDb, progressDb, catalogDb);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.Handle(new RecordLessonProgressCommand(Student2, Course1, Lesson1, 60), CancellationToken.None));
    }

    // ─── Test 2: Get Course Progress Query ───────────────────────────────────

    [Fact]
    public async Task GetCourseProgress_ShouldReturnSummaryWithLessons()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedEnrollment(sp, Student1, Course1);

        // Add some progress
        using (var scope = sp.CreateScope())
        {
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var pDb = scope.ServiceProvider.GetRequiredService<ILearningProgressDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var handler = new RecordLessonProgressCommandHandler(lDb, pDb, cDb);
            await handler.Handle(new RecordLessonProgressCommand(Student1, Course1, Lesson1, 180, MarkAsCompleted: true), CancellationToken.None);
        }

        // Query summary
        using (var scope = sp.CreateScope())
        {
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var pDb = scope.ServiceProvider.GetRequiredService<ILearningProgressDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var queryHandler = new GetCourseProgressQueryHandler(lDb, pDb, cDb);

            var summary = await queryHandler.Handle(new GetCourseProgressQuery(Student1, Course1), CancellationToken.None);

            Assert.Equal(Student1, summary.StudentId);
            Assert.Equal(Course1, summary.CourseId);
            Assert.Equal(2, summary.TotalLessons);
            Assert.Equal(1, summary.CompletedLessonsCount);
            Assert.Single(summary.Lessons);
            Assert.Contains(summary.Lessons, lesson => lesson.LessonId == Lesson1);
        }
    }

    // ─── Test 3: Playback URL Query ──────────────────────────────────────────

    [Fact]
    public async Task GetLessonPlaybackUrl_EnrolledStudent_ShouldReturnSignedUrl()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedEnrollment(sp, Student1, Course1);

        using var scope = sp.CreateScope();
        var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var fileStorage = scope.ServiceProvider.GetRequiredService<IFileStorage>();

        var queryHandler = new GetLessonPlaybackUrlQueryHandler(lDb, cDb, fileStorage);
        var result = await queryHandler.Handle(new GetLessonPlaybackUrlQuery(Student1, Course1, Lesson1), CancellationToken.None);

        Assert.NotNull(result.PlaybackUrl);
        Assert.Contains("cdn.3dplatform.com", result.PlaybackUrl);
        Assert.Contains("expires=", result.PlaybackUrl);
    }

    [Fact]
    public async Task GetLessonPlaybackUrl_NotEnrolledStudent_ShouldThrowUnauthorized()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using var scope = sp.CreateScope();
        var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var fileStorage = scope.ServiceProvider.GetRequiredService<IFileStorage>();

        var queryHandler = new GetLessonPlaybackUrlQueryHandler(lDb, cDb, fileStorage);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            queryHandler.Handle(new GetLessonPlaybackUrlQuery(Student2, Course1, Lesson1), CancellationToken.None));
    }

    [Fact]
    public async Task GetLessonPlaybackUrl_TamperedStorageKey_ShouldStillServeOnlyTheLessonsFile()
    {
        // SECURITY: the client can no longer pass a storage key — the handler
        // resolves the key from the Catalog lesson. Constructing the query
        // without a key is the only option, proving the attack surface is gone.
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedEnrollment(sp, Student1, Course1);

        using var scope = sp.CreateScope();
        var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var fileStorage = scope.ServiceProvider.GetRequiredService<IFileStorage>();

        var queryHandler = new GetLessonPlaybackUrlQueryHandler(lDb, cDb, fileStorage);

        // A lesson from another course does not exist in Catalog for Course1 -> throws
        var foreignLessonId = Guid.Parse("99999999-0000-0000-0000-000000000009");
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            queryHandler.Handle(new GetLessonPlaybackUrlQuery(Student1, Course1, foreignLessonId), CancellationToken.None));
    }

    // ─── Test 4: Download Token Generation & Validation ─────────────────────

    [Fact]
    public async Task DownloadToken_EnrolledUser_ShouldGenerateAndValidateToken()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedEnrollment(sp, Student1, Course1);

        using var scope = sp.CreateScope();
        var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var tokenCache = scope.ServiceProvider.GetRequiredService<IDownloadTokenCache>();
        var fileStorage = scope.ServiceProvider.GetRequiredService<IFileStorage>();

        var handler = new DownloadTokenCommandHandler(lDb, pDb, cDb, tokenCache, fileStorage);

        // 1. Generate Token — asset/lesson are resolved from Catalog by ID only
        var assetId = await SeedLessonAsset(sp, Course1, Lesson1, "vray_scene.zip", "assets/vray_scene.zip");
        var tokenResult = await handler.Handle(
            new GenerateDownloadTokenCommand(Student1, Course1, Lesson1, assetId),
            CancellationToken.None);

        Assert.NotEqual(Guid.Empty, tokenResult.Token);
        Assert.Contains(tokenResult.Token.ToString(), tokenResult.DownloadUrl);
        Assert.Equal("vray_scene.zip", tokenResult.FileName);

        // 2. Validate Token
        var validResult = await handler.Handle(
            new ValidateDownloadTokenQuery(tokenResult.Token),
            CancellationToken.None);

        Assert.True(validResult.IsValid);
        Assert.NotNull(validResult.SignedUrl);
        Assert.Equal("vray_scene.zip", validResult.FileName);

        var reusedResult = await handler.Handle(
            new ValidateDownloadTokenQuery(tokenResult.Token),
            CancellationToken.None);

        Assert.False(reusedResult.IsValid);
    }

    private static async Task<Guid> SeedLessonAsset(IServiceProvider sp, Guid courseId, Guid lessonId, string fileName, string storageKey)
    {
        using var scope = sp.CreateScope();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var asset = new LessonAsset
        {
            Id = Guid.NewGuid(),
            LessonId = lessonId,
            FileName = fileName,
            StorageKey = storageKey,
            SizeBytes = 1024,
            AllowedDownload = true
        };
        catalogDb.LessonAssets.Add(asset);
        await catalogDb.SaveChangesAsync();
        return asset.Id;
    }

    [Fact]
    public async Task DownloadToken_NotEnrolled_ShouldDenyAccess()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using var scope = sp.CreateScope();
        var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var tokenCache = scope.ServiceProvider.GetRequiredService<IDownloadTokenCache>();
        var fileStorage = scope.ServiceProvider.GetRequiredService<IFileStorage>();

        var handler = new DownloadTokenCommandHandler(lDb, pDb, cDb, tokenCache, fileStorage);

        var assetId = await SeedLessonAsset(sp, Course1, Lesson1, "vray_scene.zip", "assets/vray_scene.zip");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            handler.Handle(
                new GenerateDownloadTokenCommand(Student2, Course1, Lesson1, assetId),
                CancellationToken.None));
    }
}

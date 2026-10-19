using Application.Catalog.Commands.AddLesson;
using Application.Catalog.Commands.AddSection;
using Application.Catalog.Commands.CreateCourse;
using Application.Catalog.Commands.CreateReview;
using Application.Catalog.Commands.CourseStatus;
using Application.Catalog.Queries.GetCategories;
using Application.Catalog.Queries.GetCourseBySlug;
using Application.Catalog.Queries.GetPublishedCourses;
using Application.Catalog.Queries.GetSoftwareTags;
using Application.Common.Interfaces;
using Domain.Catalog;
using Domain.Learning;
using Domain.Payments;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Tests;

public class CatalogTests
{
    private ServiceProvider BuildServiceProvider(string dbName)
    {
        var services = new ServiceCollection();

        services.AddLogging(builder => builder.AddConsole());

        services.AddDbContext<CatalogDbContext>(options =>
            options.UseInMemoryDatabase(dbName));
        services.AddDbContext<LearningDbContext>(options =>
            options.UseInMemoryDatabase(dbName));

        services.AddScoped<ICatalogDbContext>(provider => provider.GetRequiredService<CatalogDbContext>());
        services.AddScoped<ILearningDbContext>(provider => provider.GetRequiredService<LearningDbContext>());

        return services.BuildServiceProvider();
    }

    private static async Task SeedCategoriesAndTagsAsync(IServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        
        if (!await context.Categories.AnyAsync())
        {
            context.Categories.Add(new Category
            {
                Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                Name = "3D Architecture Visualization",
                Slug = "3d-arch-viz",
                DisplayOrder = 1
            });
        }

        if (!await context.SoftwareTags.AnyAsync())
        {
            context.SoftwareTags.Add(new SoftwareTag
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
                Name = "3ds Max",
                Slug = "3ds-max"
            });
        }

        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task GetCategoriesAndSoftwareTags_ShouldReturnSeededData()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var provider = BuildServiceProvider(dbName);
        await SeedCategoriesAndTagsAsync(provider);

        using var scope = provider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

        var catHandler = new GetCategoriesQueryHandler(dbContext);
        var tagHandler = new GetSoftwareTagsQueryHandler(dbContext);

        // Act
        var categories = await catHandler.Handle(new GetCategoriesQuery(), CancellationToken.None);
        var tags = await tagHandler.Handle(new GetSoftwareTagsQuery(), CancellationToken.None);

        // Assert
        Assert.NotEmpty(categories);
        Assert.Equal("3D Architecture Visualization", categories[0].Name);

        Assert.NotEmpty(tags);
        Assert.Equal("3ds Max", tags[0].Name);
    }

    [Fact]
    public async Task FullCourseLifecycle_CreateSectionLessonSubmitApproveSearchReview()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var provider = BuildServiceProvider(dbName);
        await SeedCategoriesAndTagsAsync(provider);

        var instructorId = Guid.NewGuid();
        var studentId = Guid.NewGuid();
        var categoryId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var tagId = Guid.Parse("22222222-2222-2222-2222-222222222222");

        Guid courseId;
        Guid sectionId;
        Guid lessonId;

        // Step 1: Instructor creates draft course
        using (var scope = provider.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var createCourseHandler = new CreateCourseCommandHandler(dbContext);

            var command = new CreateCourseCommand(
                instructorId,
                "Adham Architect",
                "Mastering 3ds Max Exterior Lighting",
                "Learn professional Corona Renderer exterior lighting",
                "Complete step by step course for 3D architects",
                categoryId,
                CourseLevel.Intermediate,
                199.99m,
                149.99m,
                new List<Guid> { tagId }
            );

            courseId = await createCourseHandler.Handle(command, CancellationToken.None);
            Assert.NotEqual(Guid.Empty, courseId);
        }

        // Step 2: Instructor adds section & lesson
        using (var scope = provider.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

            var addSectionHandler = new AddSectionCommandHandler(dbContext);
            sectionId = await addSectionHandler.Handle(
                new AddSectionCommand(courseId, instructorId, "Section 1: Daylight Setup", 1),
                CancellationToken.None);

            var addLessonHandler = new AddLessonCommandHandler(dbContext);
            lessonId = await addLessonHandler.Handle(
                new AddLessonCommand(sectionId, instructorId, "Lesson 1: Sun & Sky Basics", "https://vimeo.com/preview123", 25, true, 1),
                CancellationToken.None);

            Assert.NotEqual(Guid.Empty, sectionId);
            Assert.NotEqual(Guid.Empty, lessonId);
        }

        // Step 3: Instructor submits course for review
        using (var scope = provider.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var submitHandler = new SubmitCourseForReviewCommandHandler(dbContext);
            var submitted = await submitHandler.Handle(new SubmitCourseForReviewCommand(courseId, instructorId), CancellationToken.None);
            Assert.True(submitted);
        }

        // Step 4: Admin approves course -> Published (via the admin command with reason)
        using (var scope = provider.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var approveHandler = new Application.Admin.Commands.ApproveCourseCommandHandler(dbContext);
            var approved = await approveHandler.Handle(
                new Application.Admin.Commands.ApproveCourseCommand(courseId, Approve: true),
                CancellationToken.None);
            Assert.Equal(CourseStatus.Published, approved.NewStatus);
        }

        // Step 5: Public Visitor searches for published course
        using (var scope = provider.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var searchHandler = new GetPublishedCoursesQueryHandler(dbContext);

            var result = await searchHandler.Handle(new GetPublishedCoursesQuery(Search: "Exterior Lighting"), CancellationToken.None);
            Assert.Single(result.Items);
            Assert.Equal("Mastering 3ds Max Exterior Lighting", result.Items[0].Title);
            Assert.Equal(CourseStatus.Published, result.Items[0].Status);
        }

        // Step 6: Public Visitor views details by slug
        using (var scope = provider.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var detailsHandler = new GetCourseBySlugQueryHandler(dbContext);

            var details = await detailsHandler.Handle(new GetCourseBySlugQuery("mastering-3ds-max-exterior-lighting"), CancellationToken.None);
            Assert.NotNull(details);
            Assert.Single(details.Sections);
            Assert.Single(details.Sections[0].Lessons);
            Assert.True(details.Sections[0].Lessons[0].IsPreview);
            Assert.Equal("https://vimeo.com/preview123", details.Sections[0].Lessons[0].VideoUrl);
        }

        // Step 7: Seed enrollment (review now requires active enrollment)
        using (var scope = provider.CreateScope())
        {
            var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            learningDb.Enrollments.Add(new Enrollment
            {
                StudentId = studentId,
                CourseId = courseId,
                CourseTitle = "Mastering 3ds Max Exterior Lighting",
                CourseSlug = "mastering-3ds-max-exterior-lighting",
                Source = EnrollmentSource.Purchase,
                GrantedAt = DateTime.UtcNow
            });
            await learningDb.SaveChangesAsync();
        }

        // Step 8: Student posts a review (now requires enrollment + defaults to Pending)
        using (var scope = provider.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var reviewHandler = new CreateReviewCommandHandler(dbContext, learningDb);

            var reviewId = await reviewHandler.Handle(
                new CreateReviewCommand(courseId, studentId, "Hazem Student", 5, "Amazing course for archviz!"),
                CancellationToken.None);

            Assert.NotEqual(Guid.Empty, reviewId);

            // Review defaults to Pending — TotalReviews stays 0 until admin approves
            var updatedCourse = await dbContext.Courses.FindAsync(courseId);
            Assert.NotNull(updatedCourse);
            Assert.Equal(0, updatedCourse.TotalReviews); // Pending, not Approved yet
        }
    }

    [Fact]
    public async Task CreateReview_NotEnrolled_ShouldReject()
    {
        var provider = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedCategoriesAndTagsAsync(provider);

        var courseId = Guid.NewGuid();
        var studentId = Guid.NewGuid();

        using var scope = provider.CreateScope();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();

        catalogDb.Courses.Add(new Course
        {
            Id = courseId,
            Title = "Review Course",
            Slug = "review-course",
            InstructorId = Guid.NewGuid(),
            InstructorName = "Instructor",
            CategoryId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Status = CourseStatus.Published
        });
        await catalogDb.SaveChangesAsync();

        var handler = new CreateReviewCommandHandler(catalogDb, learningDb);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.Handle(
                new CreateReviewCommand(courseId, studentId, "Student", 5, "Great course"),
                CancellationToken.None));
    }

    [Fact]
    public async Task CreateReview_Duplicate_ShouldRejectAndKeepFirstPending()
    {
        var provider = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedCategoriesAndTagsAsync(provider);

        var courseId = Guid.NewGuid();
        var studentId = Guid.NewGuid();

        using var scope = provider.CreateScope();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();

        catalogDb.Courses.Add(new Course
        {
            Id = courseId,
            Title = "Duplicate Review Course",
            Slug = "duplicate-review-course",
            InstructorId = Guid.NewGuid(),
            InstructorName = "Instructor",
            CategoryId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Status = CourseStatus.Published
        });
        learningDb.Enrollments.Add(new Enrollment
        {
            StudentId = studentId,
            CourseId = courseId,
            CourseTitle = "Duplicate Review Course",
            CourseSlug = "duplicate-review-course",
            GrantedAt = DateTime.UtcNow
        });
        await catalogDb.SaveChangesAsync();
        await learningDb.SaveChangesAsync();

        var handler = new CreateReviewCommandHandler(catalogDb, learningDb);
        var reviewId = await handler.Handle(
            new CreateReviewCommand(courseId, studentId, "Student", 5, "Great course"),
            CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.Handle(
                new CreateReviewCommand(courseId, studentId, "Student", 4, "Second review"),
                CancellationToken.None));

        var review = await catalogDb.Reviews.SingleAsync(r => r.Id == reviewId);
        Assert.Equal(ReviewModerationStatus.Pending, review.ModerationStatus);
        Assert.Equal(1, await catalogDb.Reviews.CountAsync(r => r.CourseId == courseId && r.StudentId == studentId));
    }
}

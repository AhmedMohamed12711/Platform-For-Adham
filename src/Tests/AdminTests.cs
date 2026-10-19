using Application.Admin.Commands;
using Application.Admin.Queries;
using Application.Common.Interfaces;
using Domain.Catalog;
using Domain.Identity;
using Domain.Learning;
using Domain.Payments;
using Infrastructure.Identity;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Tests;

public class AdminTests
{
    private static readonly Guid Course1 = Guid.Parse("11111111-1111-1111-1111-111111111111");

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

        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task ApproveCourse_ShouldChangeCourseStatusToPublished()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        // Seed a draft course
        using (var scope = sp.CreateScope())
        {
            var catDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            catDb.Courses.Add(new Course
            {
                Id = Course1,
                Title = "V-Ray 6 Masterclass",
                Slug = "vray-6-masterclass",
                Status = CourseStatus.Draft,
                Price = 99.99m
            });
            await catDb.SaveChangesAsync();
        }

        // Execute Approve Command
        using (var scope = sp.CreateScope())
        {
            var catDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var handler = new ApproveCourseCommandHandler(catDb);

            var result = await handler.Handle(new ApproveCourseCommand(Course1, Approve: true), CancellationToken.None);

            Assert.Equal(Course1, result.CourseId);
            Assert.Equal(CourseStatus.Published, result.NewStatus);
        }

        // Verify status in DB
        using (var scope = sp.CreateScope())
        {
            var catDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var course = await catDb.Courses.FindAsync(Course1);
            Assert.NotNull(course);
            Assert.Equal(CourseStatus.Published, course.Status);
        }
    }

    [Fact]
    public async Task GetAdminStatistics_ShouldReturnAccurateTotals()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        // Seed data
        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var iDb = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();

            // Orders
            pDb.Orders.Add(new Order
            {
                StudentId = Guid.NewGuid(),
                Status = OrderStatus.Paid,
                TotalAfterCoupon = 150.00m
            });
            await pDb.SaveChangesAsync();

            // Users
            iDb.Users.Add(new User { Email = "admin@3d.com", UserName = "admin@3d.com" });
            await iDb.SaveChangesAsync();

            // Course
            cDb.Courses.Add(new Course { Title = "Corona Renderer", Status = CourseStatus.Published, Price = 150.00m });
            await cDb.SaveChangesAsync();

            // Enrollment
            lDb.Enrollments.Add(new Enrollment { StudentId = Guid.NewGuid(), CourseId = Course1 });
            await lDb.SaveChangesAsync();
        }

        // Execute Query
        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var iDb = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();

            var handler = new GetAdminStatisticsQueryHandler(pDb, cDb, lDb, iDb);
            var stats = await handler.Handle(new GetAdminStatisticsQuery(), CancellationToken.None);

            Assert.Equal(150.00m, stats.TotalRevenue);
            Assert.Equal(1, stats.TotalPaidOrders);
            Assert.Equal(1, stats.TotalRegisteredUsers);
            Assert.Equal(1, stats.TotalPublishedCourses);
            Assert.Equal(1, stats.TotalActiveEnrollments);
        }
    }
}

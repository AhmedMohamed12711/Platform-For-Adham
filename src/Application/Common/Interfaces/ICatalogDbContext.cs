using Domain.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Application.Common.Interfaces;

public interface ICatalogDbContext
{
    DatabaseFacade Database { get; }
    DbSet<Category> Categories { get; }
    DbSet<SoftwareTag> SoftwareTags { get; }
    DbSet<Course> Courses { get; }
    DbSet<CourseSoftwareTag> CourseSoftwareTags { get; }
    DbSet<Section> Sections { get; }
    DbSet<Lesson> Lessons { get; }
    DbSet<LessonAsset> LessonAssets { get; }
    DbSet<Review> Reviews { get; }
    DbSet<UploadQuotaUsage> UploadQuotaUsages { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

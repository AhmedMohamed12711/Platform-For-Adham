using Application.Common.Interfaces;
using Domain.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Infrastructure.Persistence;

public class CatalogDbContext(DbContextOptions<CatalogDbContext> options)
    : DbContext(options), ICatalogDbContext
{
    public new DatabaseFacade Database => base.Database;
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<SoftwareTag> SoftwareTags => Set<SoftwareTag>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<CourseSoftwareTag> CourseSoftwareTags => Set<CourseSoftwareTag>();
    public DbSet<Section> Sections => Set<Section>();
    public DbSet<Lesson> Lessons => Set<Lesson>();
    public DbSet<LessonAsset> LessonAssets => Set<LessonAsset>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<UploadQuotaUsage> UploadQuotaUsages => Set<UploadQuotaUsage>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Category>(b =>
        {
            b.ToTable("Categories");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.Property(x => x.Slug).HasMaxLength(150).IsRequired();
            b.HasIndex(x => x.Slug).IsUnique();
        });

        builder.Entity<SoftwareTag>(b =>
        {
            b.ToTable("SoftwareTags");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(100).IsRequired();
            b.Property(x => x.Slug).HasMaxLength(100).IsRequired();
            b.HasIndex(x => x.Slug).IsUnique();
        });

        builder.Entity<CourseSoftwareTag>(b =>
        {
            b.ToTable("CourseSoftwareTags");
            b.HasKey(x => new { x.CourseId, x.SoftwareTagId });
            b.HasOne(x => x.Course)
                .WithMany(x => x.SoftwareTags)
                .HasForeignKey(x => x.CourseId);
            b.HasOne(x => x.SoftwareTag)
                .WithMany(x => x.CourseSoftwareTags)
                .HasForeignKey(x => x.SoftwareTagId);
        });

        builder.Entity<Course>(b =>
        {
            b.ToTable("Courses");
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).HasMaxLength(300).IsRequired();
            b.Property(x => x.Slug).HasMaxLength(300).IsRequired();
            b.HasIndex(x => x.Slug).IsUnique();
            b.HasIndex(x => new { x.Status, x.CreatedAt });
            b.HasIndex(x => x.InstructorId);
            b.Property(x => x.Price).HasPrecision(18, 2);
            b.Property(x => x.DiscountPrice).HasPrecision(18, 2);

            // Scene fields
            b.Property(x => x.SceneImageUrl).HasMaxLength(2000);
            b.Property(x => x.SceneFileStorageKey).HasMaxLength(500);
            b.Property(x => x.SceneFileName).HasMaxLength(260);

            b.HasOne(x => x.Category)
                .WithMany(x => x.Courses)
                .HasForeignKey(x => x.CategoryId);
        });

        builder.Entity<Section>(b =>
        {
            b.ToTable("Sections");
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).HasMaxLength(200).IsRequired();
            b.HasOne(x => x.Course)
                .WithMany(x => x.Sections)
                .HasForeignKey(x => x.CourseId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Lesson>(b =>
        {
            b.ToTable("Lessons");
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).HasMaxLength(200).IsRequired();
            b.HasOne(x => x.Section)
                .WithMany(x => x.Lessons)
                .HasForeignKey(x => x.SectionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<LessonAsset>(b =>
        {
            b.ToTable("LessonAssets");
            b.HasKey(x => x.Id);
            b.Property(x => x.FileName).HasMaxLength(250).IsRequired();
            b.HasOne(x => x.Lesson)
                .WithMany(x => x.Assets)
                .HasForeignKey(x => x.LessonId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Review>(b =>
        {
            b.ToTable("Reviews");
            b.HasKey(x => x.Id);
            b.Property(x => x.Comment).HasMaxLength(2000).IsRequired();
            b.HasIndex(x => new { x.StudentId, x.CourseId }).IsUnique();
            b.HasIndex(x => new { x.CourseId, x.ModerationStatus });
            b.HasOne(x => x.Course)
                .WithMany(x => x.Reviews)
                .HasForeignKey(x => x.CourseId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UploadQuotaUsage>(b =>
        {
            b.ToTable("UploadQuotaUsages");
            b.HasKey(x => x.Id);
            b.Property(x => x.DayUtc).HasColumnType("date");
            b.HasIndex(x => new { x.UserId, x.DayUtc }).IsUnique();
        });
    }
}

using Application.Common.Interfaces;
using Domain.Community;
using Domain.Learning;
using Domain.Quizzes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Infrastructure.Persistence;

public class LearningDbContext(DbContextOptions<LearningDbContext> options)
    : DbContext(options), ILearningDbContext, ILearningProgressDbContext
{
    public new DatabaseFacade Database => base.Database;
    public DbSet<Enrollment> Enrollments => Set<Enrollment>();
    public DbSet<LessonProgress> LessonProgressRecords => Set<LessonProgress>();
    public DbSet<Certificate> Certificates => Set<Certificate>();
    public DbSet<Quiz> Quizzes => Set<Quiz>();
    public DbSet<QuizAttempt> QuizAttempts => Set<QuizAttempt>();
    public DbSet<DiscussionPost> DiscussionPosts => Set<DiscussionPost>();
    public DbSet<DiscussionReply> DiscussionReplies => Set<DiscussionReply>();
    public DbSet<DownloadToken> DownloadTokens => Set<DownloadToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Enrollment>(b =>
        {
            b.ToTable("Enrollments");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.StudentId, x.CourseId }).IsUnique();
        });

        builder.Entity<LessonProgress>(b =>
        {
            b.ToTable("LessonProgress");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.StudentId, x.LessonId }).IsUnique();
            b.HasIndex(x => new { x.StudentId, x.CourseId });
        });

        builder.Entity<DownloadToken>(b =>
        {
            b.ToTable("DownloadTokens");
            b.HasKey(x => x.Id);
            b.Ignore(x => x.Token);
            b.Ignore(x => x.UserId);
            b.Ignore(x => x.ResourceKey);
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            b.Property(x => x.StorageKey).HasMaxLength(1000).IsRequired();
            b.Property(x => x.FileName).HasMaxLength(255).IsRequired();
        });

        builder.Entity<Certificate>(b =>
        {
            b.ToTable("Certificates");
            b.HasKey(x => x.Id);
            b.Property(x => x.VerificationCode).HasMaxLength(64).IsRequired();
            b.HasIndex(x => x.VerificationCode).IsUnique();
            b.HasIndex(x => new { x.StudentId, x.CourseId });
        });

        builder.Entity<DiscussionPost>(b =>
        {
            b.ToTable("DiscussionPosts");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.CourseId, x.CreatedAt });
            b.HasMany(x => x.Replies)
                .WithOne()
                .HasForeignKey(x => x.PostId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DiscussionReply>(b =>
        {
            b.ToTable("DiscussionReplies");
            b.HasKey(x => x.Id);
        });
    }
}

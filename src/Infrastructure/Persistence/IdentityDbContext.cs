using Application.Common.Interfaces;
using Domain.Cms;
using Domain.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence;

/// <summary>
/// Identity module database context. Each module owns its own DbContext
/// and its own set of tables — no cross-module foreign keys.
/// Also hosts CMS entities (cross-cutting, no separate module needed).
/// </summary>
public class IdentityDbContext(DbContextOptions<IdentityDbContext> options)
    : IdentityDbContext<User, Microsoft.AspNetCore.Identity.IdentityRole<Guid>, Guid>(options), IIdentityDbContext, ICmsDbContext
{
    public DbSet<PasswordResetOtp> PasswordResetOtps => Set<PasswordResetOtp>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<HomePageContent> HomePageContents => Set<HomePageContent>();
    public DbSet<NewsletterSubscription> NewsletterSubscriptions => Set<NewsletterSubscription>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<User>(b =>
        {
            b.ToTable("Users");
            b.Property(u => u.FullName).HasMaxLength(200).IsRequired();
            b.Property(u => u.AvatarUrl).HasMaxLength(500);
            b.Property(u => u.Bio).HasMaxLength(2000);
        });

        builder.Entity<Microsoft.AspNetCore.Identity.IdentityRole<Guid>>(b =>
        {
            b.ToTable("Roles");
        });

        builder.Entity<PasswordResetOtp>(b =>
        {
            b.ToTable("PasswordResetOtps");
            b.HasKey(x => x.Id);
            b.Property(x => x.Code).HasMaxLength(6).IsRequired();
            b.HasIndex(x => new { x.UserId, x.CreatedAt });
        });

        builder.Entity<RefreshToken>(b =>
        {
            b.ToTable("RefreshTokens");
            b.HasKey(x => x.Id);
            b.Property(x => x.TokenHash).HasMaxLength(256).IsRequired();
            b.HasIndex(x => x.TokenHash);
            b.HasIndex(x => x.UserId);
            b.Ignore(x => x.IsExpired);
            b.Ignore(x => x.IsRevoked);
            b.Ignore(x => x.IsActive);
        });

        builder.Entity<HomePageContent>(b =>
        {
            b.ToTable("HomePageContent");
            b.HasKey(x => x.Id);
            b.Property(x => x.HeroTitle).HasMaxLength(500);
            b.Property(x => x.HeroSubtitle).HasMaxLength(1000);
        });

        builder.Entity<NewsletterSubscription>(b =>
        {
            b.ToTable("NewsletterSubscriptions");
            b.HasKey(x => x.Id);
            b.Property(x => x.Email).HasMaxLength(256).IsRequired();
            b.HasIndex(x => x.Email).IsUnique();
        });
    }
}

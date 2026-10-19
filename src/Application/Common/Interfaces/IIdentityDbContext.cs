using Domain.Identity;
using Domain.Cms;
using Microsoft.EntityFrameworkCore;

namespace Application.Common.Interfaces;

public interface IIdentityDbContext
{
    DbSet<User> Users { get; }
    DbSet<PasswordResetOtp> PasswordResetOtps { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface ICmsDbContext
{
    DbSet<HomePageContent> HomePageContents { get; }
    DbSet<NewsletterSubscription> NewsletterSubscriptions { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

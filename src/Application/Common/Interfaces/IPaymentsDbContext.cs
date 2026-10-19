using Domain.Community;
using Domain.Learning;
using Domain.Payments;
using Domain.Quizzes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Application.Common.Interfaces;

public interface IPaymentsDbContext
{
    DatabaseFacade Database { get; }
    DbSet<Cart> Carts { get; }
    DbSet<CartItem> CartItems { get; }
    DbSet<Order> Orders { get; }
    DbSet<OrderItem> OrderItems { get; }
    DbSet<Payment> Payments { get; }
    DbSet<Coupon> Coupons { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface ILearningDbContext
{
    DatabaseFacade Database { get; }
    DbSet<Enrollment> Enrollments { get; }
    DbSet<Certificate> Certificates { get; }
    DbSet<Quiz> Quizzes { get; }
    DbSet<QuizAttempt> QuizAttempts { get; }
    DbSet<DiscussionPost> DiscussionPosts { get; }
    DbSet<DiscussionReply> DiscussionReplies { get; }
    DbSet<DownloadToken> DownloadTokens { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

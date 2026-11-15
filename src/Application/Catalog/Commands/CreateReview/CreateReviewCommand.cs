using Application.Common.Interfaces;
using Application.Common.Security;
using Domain.Catalog;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
namespace Application.Catalog.Commands.CreateReview;

public record CreateReviewCommand(
    Guid CourseId,
    Guid StudentId,
    int Rating,
    string Comment,
    string? StudentName = null
) : IRequest<Guid>
{
    public CreateReviewCommand(Guid courseId, Guid studentId, string studentName, int rating, string comment)
        : this(courseId, studentId, rating, comment, studentName)
    {
    }
}

public class CreateReviewCommandValidator : AbstractValidator<CreateReviewCommand>
{
    public CreateReviewCommandValidator()
    {
        RuleFor(x => x.CourseId).NotEmpty();
        RuleFor(x => x.StudentId).NotEmpty();
        RuleFor(x => x.Rating).InclusiveBetween(1, 5);
        RuleFor(x => x.Comment).NotEmpty().MaximumLength(2000);
    }
}

public class CreateReviewCommandHandler(
    ICatalogDbContext dbContext,
    ILearningDbContext learningDb,
    IIdentityDbContext? identityDb = null,
    ICurrentUserService? currentUser = null)
    : IRequestHandler<CreateReviewCommand, Guid>
{
    public async Task<Guid> Handle(CreateReviewCommand request, CancellationToken cancellationToken)
    {
        var studentId = CurrentUserGuard.ResolveUserId(currentUser, request.StudentId, "student");

        var course = await dbContext.Courses
            .Include(c => c.Reviews)
            .FirstOrDefaultAsync(c => c.Id == request.CourseId, cancellationToken);

        if (course == null)
        {
            throw new KeyNotFoundException($"Course '{request.CourseId}' not found.");
        }

        // SECURITY: Verify student has active enrollment
        var isEnrolled = await learningDb.Enrollments
            .AsNoTracking()
            .AnyAsync(e => e.StudentId == studentId 
                        && e.CourseId == request.CourseId 
                        && !e.IsRevoked, cancellationToken);

        if (!isEnrolled)
        {
            throw new InvalidOperationException("You must be enrolled in this course to leave a review.");
        }

        // SECURITY: Reject duplicate reviews (one per student per course)
        var alreadyReviewed = await dbContext.Reviews
            .AsNoTracking()
            .AnyAsync(r => r.StudentId == studentId && r.CourseId == request.CourseId, cancellationToken);

        if (alreadyReviewed)
        {
            throw new InvalidOperationException("You have already reviewed this course.");
        }

        // SECURITY: Get student name from the database when identityDb is available; fallback to user profile or request name
        string studentName = "Student";
        if (identityDb != null)
        {
            var dbName = await identityDb.Users
                .AsNoTracking()
                .Where(u => u.Id == studentId)
                .Select(u => string.IsNullOrWhiteSpace(u.FullName) ? u.Email ?? "Student" : u.FullName)
                .FirstOrDefaultAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(dbName))
            {
                studentName = dbName;
            }
            else if (!string.IsNullOrWhiteSpace(request.StudentName))
            {
                studentName = request.StudentName;
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.StudentName))
        {
            studentName = request.StudentName;
        }

        var review = new Review
        {
            CourseId = request.CourseId,
            StudentId = studentId,
            StudentName = studentName,
            Rating = request.Rating,
            Comment = request.Comment,
            ModerationStatus = ReviewModerationStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        dbContext.Reviews.Add(review);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Recalculate average rating & review count (only approved reviews)
        var approvedReviews = await dbContext.Reviews
            .Where(r => r.CourseId == request.CourseId && r.ModerationStatus == ReviewModerationStatus.Approved)
            .ToListAsync(cancellationToken);

        course.TotalReviews = approvedReviews.Count;
        course.AverageRating = approvedReviews.Count != 0 ? Math.Round(approvedReviews.Average(r => r.Rating), 1) : 0;

        await dbContext.SaveChangesAsync(cancellationToken);

        return review.Id;
    }
}

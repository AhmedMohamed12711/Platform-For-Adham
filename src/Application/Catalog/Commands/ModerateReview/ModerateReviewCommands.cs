using Application.Catalog.DTOs;
using Application.Common.Interfaces;
using Domain.Catalog;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Commands.ModerateReview;

// ─── Admin: Moderate Review ───────────────────────────────────────────────────

public record ModerateReviewCommand(Guid ReviewId, ReviewModerationStatus NewStatus) : IRequest<bool>;

public class ModerateReviewCommandValidator : AbstractValidator<ModerateReviewCommand>
{
    public ModerateReviewCommandValidator()
    {
        RuleFor(x => x.ReviewId).NotEmpty();
        RuleFor(x => x.NewStatus).IsInEnum();
    }
}

public class ModerateReviewCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<ModerateReviewCommand, bool>
{
    public async Task<bool> Handle(ModerateReviewCommand request, CancellationToken cancellationToken)
    {
        var review = await dbContext.Reviews
            .Include(r => r.Course).ThenInclude(c => c.Reviews)
            .FirstOrDefaultAsync(r => r.Id == request.ReviewId, cancellationToken);

        if (review == null)
            throw new KeyNotFoundException($"Review '{request.ReviewId}' not found.");

        review.ModerationStatus = request.NewStatus;
        await dbContext.SaveChangesAsync(cancellationToken);

        // Recalculate course rating after moderation change
        var approvedReviews = await dbContext.Reviews
            .Where(r => r.CourseId == review.CourseId && r.ModerationStatus == ReviewModerationStatus.Approved)
            .ToListAsync(cancellationToken);

        review.Course.TotalReviews = approvedReviews.Count;
        review.Course.AverageRating = approvedReviews.Count != 0
            ? Math.Round(approvedReviews.Average(r => r.Rating), 1) : 0;

        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

// ─── Admin: Get Pending Reviews ───────────────────────────────────────────────

public record GetPendingReviewsQuery : IRequest<IReadOnlyList<ReviewModerationDto>>;

public record ReviewModerationDto(
    Guid Id,
    Guid CourseId,
    string CourseTitle,
    Guid StudentId,
    string StudentName,
    int Rating,
    string Comment,
    ReviewModerationStatus ModerationStatus,
    DateTime CreatedAt);

public class GetPendingReviewsQueryHandler(ICatalogDbContext dbContext)
    : IRequestHandler<GetPendingReviewsQuery, IReadOnlyList<ReviewModerationDto>>
{
    public async Task<IReadOnlyList<ReviewModerationDto>> Handle(GetPendingReviewsQuery request, CancellationToken cancellationToken)
    {
        return await dbContext.Reviews
            .AsNoTracking()
            .Include(r => r.Course)
            .Where(r => r.ModerationStatus == ReviewModerationStatus.Pending)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new ReviewModerationDto(
                r.Id, r.CourseId, r.Course.Title,
                r.StudentId, r.StudentName,
                r.Rating, r.Comment, r.ModerationStatus, r.CreatedAt))
            .ToListAsync(cancellationToken);
    }
}

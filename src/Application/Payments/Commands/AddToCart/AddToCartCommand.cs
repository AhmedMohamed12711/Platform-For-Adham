using Application.Common.Interfaces;
using Application.Common.Security;
using Domain.Catalog;
using Domain.Payments;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Commands.AddToCart;

/// <summary>
/// Add a course to the student's cart.
/// Price/DiscountPrice are loaded server-side from Catalog — never trust client-sent prices.
/// </summary>
public record AddToCartCommand(
    Guid StudentId,
    Guid CourseId
) : IRequest<Guid>;

public class AddToCartCommandValidator : AbstractValidator<AddToCartCommand>
{
    public AddToCartCommandValidator()
    {
        RuleFor(x => x.StudentId).NotEmpty();
        RuleFor(x => x.CourseId).NotEmpty();
    }
}

public class AddToCartCommandHandler(
    IPaymentsDbContext dbContext,
    ILearningDbContext learningDb,
    ICatalogDbContext catalogDb,
    ICurrentUserService? currentUser = null)
    : IRequestHandler<AddToCartCommand, Guid>
{
    public async Task<Guid> Handle(AddToCartCommand request, CancellationToken cancellationToken)
    {
        var studentId = CurrentUserGuard.ResolveUserId(currentUser, request.StudentId, "student");

        // Load course from Catalog — server-side pricing, never trust client
        var course = await catalogDb.Courses
            .AsNoTracking()
            .Where(c => c.Id == request.CourseId && c.Status == CourseStatus.Published)
            .Select(c => new { c.Id, c.Title, c.Slug, c.ThumbnailUrl, c.InstructorName, c.Price, c.DiscountPrice })
            .FirstOrDefaultAsync(cancellationToken);

        if (course == null)
            throw new InvalidOperationException("Course not found or is not published.");

        // Guard: already enrolled
        var isEnrolled = await learningDb.Enrollments
            .AsNoTracking()
            .AnyAsync(e => e.StudentId == studentId 
                        && e.CourseId == request.CourseId 
                        && !e.IsRevoked, cancellationToken);

        if (isEnrolled)
            throw new InvalidOperationException($"You are already enrolled in '{course.Title}'.");

        // Look up Cart Id (no tracking — we only need the Id)
        var existingCartId = await dbContext.Carts
            .AsNoTracking()
            .Where(c => c.StudentId == studentId)
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(cancellationToken);

        Guid cartId;

        if (existingCartId == null)
        {
            // Create a new cart
            var newCart = new Cart { StudentId = studentId };
            dbContext.Carts.Add(newCart);
            await dbContext.SaveChangesAsync(cancellationToken);
            cartId = newCart.Id;
        }
        else
        {
            cartId = existingCartId.Value;
        }

        // Check if course already in cart (no tracking)
        var alreadyExists = await dbContext.CartItems
            .AsNoTracking()
            .AnyAsync(i => i.CartId == cartId && i.CourseId == request.CourseId, cancellationToken);

        if (alreadyExists)
            return cartId; // Idempotent

        // Add item with server-side prices from Catalog
        var item = new CartItem
        {
            CartId = cartId,
            CourseId = course.Id,
            CourseTitle = course.Title,
            CourseSlug = course.Slug,
            CourseThumbnailUrl = course.ThumbnailUrl,
            InstructorName = course.InstructorName,
            Price = course.Price,
            DiscountPrice = course.DiscountPrice
        };

        dbContext.CartItems.Add(item);
        await dbContext.SaveChangesAsync(cancellationToken);
        return cartId;
    }
}

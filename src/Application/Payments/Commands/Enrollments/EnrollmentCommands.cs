using Application.Common.Interfaces;
using Domain.Learning;
using Domain.Payments;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Commands.Enrollments;

// ─── Admin Grant Enrollment ───────────────────────────────────────────────────

public record AdminGrantEnrollmentCommand(
    Guid StudentId,
    Guid CourseId,
    string CourseTitle,
    string CourseSlug,
    DateTime? ExpiresAt
) : IRequest<Guid>;

public class AdminGrantEnrollmentCommandHandler(ILearningDbContext learningDbContext)
    : IRequestHandler<AdminGrantEnrollmentCommand, Guid>
{
    public async Task<Guid> Handle(AdminGrantEnrollmentCommand request, CancellationToken cancellationToken)
    {
        var exists = await learningDbContext.Enrollments
            .AnyAsync(e => e.StudentId == request.StudentId && e.CourseId == request.CourseId, cancellationToken);

        if (exists)
            throw new InvalidOperationException("Student is already enrolled in this course.");

        var enrollment = new Enrollment
        {
            StudentId = request.StudentId,
            CourseId = request.CourseId,
            CourseTitle = request.CourseTitle,
            CourseSlug = request.CourseSlug,
            Source = EnrollmentSource.AdminGrant,
            GrantedAt = DateTime.UtcNow,
            ExpiresAt = request.ExpiresAt
        };

        learningDbContext.Enrollments.Add(enrollment);
        await learningDbContext.SaveChangesAsync(cancellationToken);

        return enrollment.Id;
    }
}

// ─── Revoke Enrollment ────────────────────────────────────────────────────────

public record RevokeEnrollmentCommand(Guid StudentId, Guid CourseId) : IRequest<bool>;

public class RevokeEnrollmentCommandHandler(ILearningDbContext learningDbContext)
    : IRequestHandler<RevokeEnrollmentCommand, bool>
{
    public async Task<bool> Handle(RevokeEnrollmentCommand request, CancellationToken cancellationToken)
    {
        var enrollment = await learningDbContext.Enrollments
            .FirstOrDefaultAsync(e => e.StudentId == request.StudentId && e.CourseId == request.CourseId, cancellationToken);

        if (enrollment == null) return false;

        learningDbContext.Enrollments.Remove(enrollment);
        await learningDbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

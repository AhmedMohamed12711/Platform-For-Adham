using Application.Common.Interfaces;
using Application.Payments.DTOs;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Payments.Queries;

// ─── Get My Enrollments ───────────────────────────────────────────────────────

public record GetMyEnrollmentsQuery(Guid StudentId) : IRequest<IReadOnlyList<EnrollmentDto>>;

public class GetMyEnrollmentsQueryHandler(ILearningDbContext dbContext)
    : IRequestHandler<GetMyEnrollmentsQuery, IReadOnlyList<EnrollmentDto>>
{
    public async Task<IReadOnlyList<EnrollmentDto>> Handle(GetMyEnrollmentsQuery request, CancellationToken cancellationToken)
    {
        return await dbContext.Enrollments
            .AsNoTracking()
            .Where(e => e.StudentId == request.StudentId)
            .OrderByDescending(e => e.GrantedAt)
            .Select(e => new EnrollmentDto(
                e.Id, e.StudentId, e.CourseId, e.CourseTitle,
                e.CourseSlug, e.GrantedAt, e.ExpiresAt, e.IsActive
            ))
            .ToListAsync(cancellationToken);
    }
}

// ─── Check Enrollment ─────────────────────────────────────────────────────────

public record IsEnrolledQuery(Guid StudentId, Guid CourseId) : IRequest<bool>;

public class IsEnrolledQueryHandler(ILearningDbContext dbContext)
    : IRequestHandler<IsEnrolledQuery, bool>
{
    public async Task<bool> Handle(IsEnrolledQuery request, CancellationToken cancellationToken)
    {
        return await dbContext.Enrollments
            .AsNoTracking()
            .AnyAsync(e => e.StudentId == request.StudentId && e.CourseId == request.CourseId, cancellationToken);
    }
}

// ─── Get Student Enrollments (Admin) ─────────────────────────────────────────

public record GetStudentEnrollmentsQuery(Guid StudentId) : IRequest<IReadOnlyList<EnrollmentDto>>;

public class GetStudentEnrollmentsQueryHandler(ILearningDbContext dbContext)
    : IRequestHandler<GetStudentEnrollmentsQuery, IReadOnlyList<EnrollmentDto>>
{
    public async Task<IReadOnlyList<EnrollmentDto>> Handle(GetStudentEnrollmentsQuery request, CancellationToken cancellationToken)
    {
        return await dbContext.Enrollments
            .AsNoTracking()
            .Where(e => e.StudentId == request.StudentId)
            .Select(e => new EnrollmentDto(
                e.Id, e.StudentId, e.CourseId, e.CourseTitle,
                e.CourseSlug, e.GrantedAt, e.ExpiresAt, e.IsActive
            ))
            .ToListAsync(cancellationToken);
    }
}

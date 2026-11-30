using Domain.Learning;
using Domain.Payments;

namespace Application.Common.Interfaces;

public record EnrollmentGrantResult(int GrantedCount, int SkippedCount);

/// <summary>
/// Centralized service for granting course enrollments, updating course enrollment counts atomically,
/// and clearing the student's cart. Caller owns transaction boundaries and SaveChangesAsync.
/// </summary>
public interface IEnrollmentService
{
    Task<EnrollmentGrantResult> GrantAsync(
        Order order,
        EnrollmentSource source,
        bool clearCart = true,
        CancellationToken cancellationToken = default);

    Task IncrementEnrolledStudentsCountAsync(
        IEnumerable<Guid> courseIds,
        CancellationToken cancellationToken = default);
}


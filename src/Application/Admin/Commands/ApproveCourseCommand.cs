using Application.Common.Interfaces;
using Domain.Catalog;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Admin.Commands;

public record ApproveCourseCommand(
    Guid CourseId,
    bool Approve,
    string? RejectionReason = null) : IRequest<ApproveCourseResultDto>;

public record ApproveCourseResultDto(
    Guid CourseId,
    string CourseTitle,
    CourseStatus NewStatus,
    string Message);

public class ApproveCourseCommandHandler(ICatalogDbContext catalogDb)
    : IRequestHandler<ApproveCourseCommand, ApproveCourseResultDto>
{
    public async Task<ApproveCourseResultDto> Handle(ApproveCourseCommand request, CancellationToken cancellationToken)
    {
        var course = await catalogDb.Courses
            .FirstOrDefaultAsync(c => c.Id == request.CourseId, cancellationToken);

        if (course == null)
        {
            throw new KeyNotFoundException($"Course with ID '{request.CourseId}' was not found.");
        }

        if (request.Approve)
        {
            course.Status = CourseStatus.Published;
            course.UpdatedAt = DateTime.UtcNow;
            await catalogDb.SaveChangesAsync(cancellationToken);

            return new ApproveCourseResultDto(
                course.Id,
                course.Title,
                course.Status,
                "Course has been approved and published successfully."
            );
        }
        else
        {
            course.Status = CourseStatus.Draft;
            course.UpdatedAt = DateTime.UtcNow;
            await catalogDb.SaveChangesAsync(cancellationToken);

            return new ApproveCourseResultDto(
                course.Id,
                course.Title,
                course.Status,
                $"Course approval was rejected. Reason: {request.RejectionReason ?? "Does not meet quality standards."}"
            );
        }
    }
}

using Application.Common.Interfaces;
using Application.Common.Security;
using Domain.Catalog;
using Domain.Learning;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Learning.Commands.Certificates;

public record IssueCertificateCommand(
    Guid StudentId,
    Guid CourseId,
    string StudentName) : IRequest<CertificateDto>;

public record VerifyCertificateQuery(string VerificationCode) : IRequest<CertificateVerificationDto?>;

public record CertificateDto(
    Guid Id,
    string VerificationCode,
    Guid StudentId,
    string StudentName,
    Guid CourseId,
    string CourseTitle,
    DateTime IssuedAt,
    string PdfUrl);

public record CertificateVerificationDto(
    bool IsValid,
    string VerificationCode,
    string StudentName,
    string CourseTitle,
    DateTime IssuedAt);

public class IssueCertificateCommandValidator : AbstractValidator<IssueCertificateCommand>
{
    public IssueCertificateCommandValidator()
    {
        RuleFor(x => x.StudentId).NotEmpty();
        RuleFor(x => x.CourseId).NotEmpty();
        RuleFor(x => x.StudentName).NotEmpty().MaximumLength(200);
    }
}

public class CertificateCommandHandler(
    ILearningDbContext learningDb,
    ILearningProgressDbContext progressDb,
    ICatalogDbContext catalogDb,
    ICurrentUserService? currentUser = null)
    : IRequestHandler<IssueCertificateCommand, CertificateDto>,
      IRequestHandler<VerifyCertificateQuery, CertificateVerificationDto?>
{
    public async Task<CertificateDto> Handle(IssueCertificateCommand request, CancellationToken cancellationToken)
    {
        var studentId = CurrentUserGuard.ResolveUserId(currentUser, request.StudentId, "student", allowAdmin: true);

        // 1. Verify Enrollment
        var enrollment = await learningDb.Enrollments
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.StudentId == studentId && e.CourseId == request.CourseId, cancellationToken);

        if (enrollment == null)
        {
            throw new InvalidOperationException("Student is not enrolled in this course.");
        }

        // 2. Check if certificate already issued
        var existingCert = await learningDb.Certificates
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.StudentId == studentId && c.CourseId == request.CourseId, cancellationToken);

        if (existingCert != null)
        {
            return new CertificateDto(
                existingCert.Id,
                existingCert.VerificationCode,
                existingCert.StudentId,
                existingCert.StudentName,
                existingCert.CourseId,
                existingCert.CourseTitle,
                existingCert.IssuedAt,
                existingCert.PdfUrl
            );
        }

        // 3. Validate completion: 100% lessons + all quizzes passed
        var totalLessons = await catalogDb.Lessons
            .AsNoTracking()
            .CountAsync(l => l.Section.CourseId == request.CourseId &&
                             l.Section.Course.Status == CourseStatus.Published, cancellationToken);

        var completedLessons = await progressDb.LessonProgressRecords
            .AsNoTracking()
            .CountAsync(p => p.EnrollmentId == enrollment.Id && p.IsCompleted, cancellationToken);

        if (totalLessons > 0 && completedLessons < totalLessons)
        {
            var pct = Math.Round((double)completedLessons / totalLessons * 100, 1);
            throw new InvalidOperationException(
                $"Cannot issue certificate. Course progress is {pct}% ({completedLessons}/{totalLessons} lessons). Complete all lessons first.");
        }

        // 4. Check all quizzes passed
        var courseQuizzes = await learningDb.Quizzes
            .AsNoTracking()
            .Where(q => q.CourseId == request.CourseId)
            .Select(q => q.Id)
            .ToListAsync(cancellationToken);

        foreach (var quizId in courseQuizzes)
        {
            var hasPassed = await learningDb.QuizAttempts
                .AsNoTracking()
                .AnyAsync(a => a.QuizId == quizId && a.StudentId == studentId && a.Passed, cancellationToken);

            if (!hasPassed)
            {
                throw new InvalidOperationException(
                    "Cannot issue certificate. Not all quizzes have been passed.");
            }
        }

        // 5. Generate unique verification code e.g. CERT-3D-A1B2C3D4
        var code = $"CERT-3D-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var cert = new Certificate
        {
            Id = Guid.NewGuid(),
            VerificationCode = code,
            EnrollmentId = enrollment.Id,
            StudentId = studentId,
            StudentName = request.StudentName,
            CourseId = request.CourseId,
            CourseTitle = enrollment.CourseTitle,
            IssuedAt = DateTime.UtcNow,
            PdfUrl = $"/api/certificates/{code}/pdf"
        };

        learningDb.Certificates.Add(cert);
        await learningDb.SaveChangesAsync(cancellationToken);

        return new CertificateDto(
            cert.Id,
            cert.VerificationCode,
            cert.StudentId,
            cert.StudentName,
            cert.CourseId,
            cert.CourseTitle,
            cert.IssuedAt,
            cert.PdfUrl
        );
    }

    public async Task<CertificateVerificationDto?> Handle(VerifyCertificateQuery request, CancellationToken cancellationToken)
    {
        var cert = await learningDb.Certificates
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.VerificationCode == request.VerificationCode, cancellationToken);

        if (cert == null)
        {
            return new CertificateVerificationDto(
                IsValid: false,
                VerificationCode: request.VerificationCode,
                StudentName: string.Empty,
                CourseTitle: string.Empty,
                IssuedAt: DateTime.MinValue
            );
        }

        return new CertificateVerificationDto(
            IsValid: true,
            VerificationCode: cert.VerificationCode,
            StudentName: cert.StudentName,
            CourseTitle: cert.CourseTitle,
            IssuedAt: cert.IssuedAt
        );
    }
}

public record GetCertificatePdfQuery(string VerificationCode) : IRequest<CertificatePdfResult?>;
public record CertificatePdfResult(byte[] PdfBytes, string FileName);

public class GetCertificatePdfQueryHandler(
    ILearningDbContext learningDb,
    ICertificateGenerator certGenerator)
    : IRequestHandler<GetCertificatePdfQuery, CertificatePdfResult?>
{
    public async Task<CertificatePdfResult?> Handle(GetCertificatePdfQuery request, CancellationToken cancellationToken)
    {
        var cert = await learningDb.Certificates
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.VerificationCode == request.VerificationCode, cancellationToken);

        if (cert == null) return null;

        var pdfBytes = certGenerator.GenerateCertificatePdf(
            cert.StudentName,
            cert.CourseTitle,
            cert.VerificationCode,
            cert.IssuedAt);

        var fileName = $"Certificate_{cert.VerificationCode}.pdf";
        return new CertificatePdfResult(pdfBytes, fileName);
    }
}

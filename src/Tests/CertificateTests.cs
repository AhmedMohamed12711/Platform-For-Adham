using Application.Common.Interfaces;
using Application.Learning.Commands.Certificates;
using Domain.Learning;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Tests;

public class CertificateTests
{
    private static readonly Guid Student1 = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Course1  = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private ServiceProvider BuildServiceProvider(string dbName)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddConsole());
        services.AddDbContext<LearningDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddDbContext<CatalogDbContext>(o => o.UseInMemoryDatabase(dbName));

        services.AddScoped<ILearningDbContext>(p => p.GetRequiredService<LearningDbContext>());
        services.AddScoped<ILearningProgressDbContext>(p => p.GetRequiredService<LearningDbContext>());
        services.AddScoped<ICatalogDbContext>(p => p.GetRequiredService<CatalogDbContext>());

        return services.BuildServiceProvider();
    }

    private static async Task SeedEnrollment(IServiceProvider sp, Guid studentId, Guid courseId)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        db.Enrollments.Add(new Enrollment
        {
            StudentId = studentId,
            CourseId = courseId,
            CourseTitle = "3D ArchViz Masterclass",
            EnrolledAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task IssueCertificate_EnrolledStudent_ShouldCreateAndVerifyCertificate()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedEnrollment(sp, Student1, Course1);

        using (var scope = sp.CreateScope())
        {
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var pDb = scope.ServiceProvider.GetRequiredService<ILearningProgressDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var handler = new CertificateCommandHandler(lDb, pDb, cDb);

            var cert = await handler.Handle(new IssueCertificateCommand(Student1, Course1, "Ahmed Mohamed"), CancellationToken.None);

            Assert.NotNull(cert.VerificationCode);
            Assert.StartsWith("CERT-3D-", cert.VerificationCode);
            Assert.Equal("Ahmed Mohamed", cert.StudentName);
            Assert.Equal("3D ArchViz Masterclass", cert.CourseTitle);
        }

        // Verify Certificate Code
        using (var scope = sp.CreateScope())
        {
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var pDb = scope.ServiceProvider.GetRequiredService<ILearningProgressDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var handler = new CertificateCommandHandler(lDb, pDb, cDb);

            // Fetch the code from DB
            var existingCert = await lDb.Certificates.FirstAsync();

            var verification = await handler.Handle(new VerifyCertificateQuery(existingCert.VerificationCode), CancellationToken.None);

            Assert.NotNull(verification);
            Assert.True(verification.IsValid);
            Assert.Equal("Ahmed Mohamed", verification.StudentName);
            Assert.Equal("3D ArchViz Masterclass", verification.CourseTitle);

            // Test PDF Generation
            var pdfGenerator = new Infrastructure.Certificates.QuestPdfCertificateGenerator();
            var pdfHandler = new GetCertificatePdfQueryHandler(lDb, pdfGenerator);
            var pdfResult = await pdfHandler.Handle(new GetCertificatePdfQuery(existingCert.VerificationCode), CancellationToken.None);

            Assert.NotNull(pdfResult);
            Assert.NotEmpty(pdfResult.PdfBytes);
            Assert.Contains(existingCert.VerificationCode, pdfResult.FileName);
        }
    }

    [Fact]
    public async Task VerifyCertificate_InvalidCode_ShouldReturnInvalid()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using var scope = sp.CreateScope();
        var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var pDb = scope.ServiceProvider.GetRequiredService<ILearningProgressDbContext>();
        var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var handler = new CertificateCommandHandler(lDb, pDb, cDb);

        var verification = await handler.Handle(new VerifyCertificateQuery("INVALID-CODE-123"), CancellationToken.None);

        Assert.NotNull(verification);
        Assert.False(verification.IsValid);
    }
}

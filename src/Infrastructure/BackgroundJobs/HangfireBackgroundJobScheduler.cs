using Application.Common.Interfaces;
using Hangfire;

namespace Infrastructure.BackgroundJobs;

public class HangfireBackgroundJobScheduler(IBackgroundJobClient backgroundJobClient) : IBackgroundJobScheduler
{
    public void EnqueueCertificateIssuing(Guid studentId, Guid courseId, string studentName)
    {
        backgroundJobClient.Enqueue<CertificateIssuingJob>(
            job => job.IssueCertificateAsync(studentId, courseId, studentName));
    }
}

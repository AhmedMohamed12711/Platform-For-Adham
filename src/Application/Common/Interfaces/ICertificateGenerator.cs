namespace Application.Common.Interfaces;

public interface ICertificateGenerator
{
    byte[] GenerateCertificatePdf(
        string studentName,
        string courseTitle,
        string verificationCode,
        DateTime issuedAt);
}

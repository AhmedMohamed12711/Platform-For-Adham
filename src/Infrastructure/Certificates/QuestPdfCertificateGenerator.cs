using Application.Common.Interfaces;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Infrastructure.Certificates;

public class QuestPdfCertificateGenerator : ICertificateGenerator
{
    static QuestPdfCertificateGenerator()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.UseSystemFonts = true;
        QuestPDF.Settings.ThrowOnMissingFontFamilies = false;
    }

    public byte[] GenerateCertificatePdf(
        string studentName,
        string courseTitle,
        string verificationCode,
        DateTime issuedAt)
    {
        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(35);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily("Lato"));

                page.Content()
                    .Border(3)
                    .BorderColor("#1B365D")
                    .Padding(30)
                    .Column(col =>
                    {
                        col.Item().AlignCenter().Text("3D LEARNING PLATFORM")
                            .FontSize(24).Bold().FontColor("#1B365D").LetterSpacing(0.1f);

                        col.Item().AlignCenter().PaddingTop(10).Text("CERTIFICATE OF COMPLETION")
                            .FontSize(18).SemiBold().FontColor("#4A5568").LetterSpacing(0.08f);

                        col.Item().AlignCenter().PaddingTop(20).Text("THIS IS PROUDLY PRESENTED TO")
                            .FontSize(11).FontColor("#718096");

                        col.Item().AlignCenter().PaddingTop(10).Text(studentName)
                            .FontSize(28).Bold().FontColor("#2B6CB0");

                        col.Item().AlignCenter().PaddingTop(15).Text("FOR SUCCESSFULLY COMPLETING ALL REQUIREMENTS AND QUIZZES FOR THE COURSE")
                            .FontSize(11).FontColor("#718096");

                        col.Item().AlignCenter().PaddingTop(10).Text(courseTitle)
                            .FontSize(20).Bold().FontColor("#1A202C");

                        col.Item().AlignCenter().PaddingTop(30).Row(row =>
                        {
                            row.RelativeItem().Column(c =>
                            {
                                c.Item().Text($"Issued Date: {issuedAt:yyyy-MM-dd}").FontSize(10).FontColor("#718096");
                                c.Item().Text($"Verification Code: {verificationCode}").FontSize(10).Bold().FontColor("#1B365D");
                            });

                            row.RelativeItem().AlignRight().Column(c =>
                            {
                                c.Item().Text("3D Platform Authorized").FontSize(11).Bold().FontColor("#1B365D");
                                c.Item().Text("Verified Certificate").FontSize(10).FontColor("#718096");
                            });
                        });
                    });
            });
        });

        return document.GeneratePdf();
    }
}

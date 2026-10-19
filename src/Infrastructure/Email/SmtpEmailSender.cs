using System.Net;
using System.Net.Mail;
using Application.Common.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Email;

public class SmtpEmailSender(
    IOptions<EmailSettings> options,
    ILogger<SmtpEmailSender> logger)
    : IEmailSender
{
    private readonly EmailSettings _settings = options.Value;

    public async Task SendEmailAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Sending email to {ToEmail} with Subject: '{Subject}'", toEmail, subject);

        if (string.IsNullOrWhiteSpace(_settings.Password))
        {
            logger.LogWarning(
                "[DEV MODE] Email password is not configured in EmailSettings. Skipping SMTP send. Email body:\n{Body}",
                body);
            return;
        }

        try
        {
            using var message = new MailMessage();
            message.From = new MailAddress(_settings.SenderEmail, _settings.SenderName);
            message.To.Add(new MailAddress(toEmail));
            message.Subject = subject;
            message.Body = body;
            message.IsBodyHtml = true;

            using var client = new SmtpClient(_settings.SmtpServer, _settings.Port);
            client.Credentials = new NetworkCredential(_settings.SenderEmail, _settings.Password);
            client.EnableSsl = _settings.EnableSsl;

            await client.SendMailAsync(message, cancellationToken);
            logger.LogInformation("Email sent successfully to {ToEmail}", toEmail);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send email to {ToEmail}. Fallback logged body: {Body}", toEmail, body);
            // Non-blocking in dev if SMTP fails
        }
    }
}

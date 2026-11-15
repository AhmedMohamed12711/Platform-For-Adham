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
            // If SMTP is explicitly disabled via config, skip silently
            if (_settings.Disabled)
            {
                logger.LogInformation("SMTP is disabled. Email to {ToEmail} skipped.", toEmail);
                return;
            }
            // Otherwise, log an error — missing credentials is a misconfiguration
            logger.LogError(
                "SMTP credentials are not configured. Email to {ToEmail} with subject '{Subject}' was NOT sent. Set EmailSettings:Password.",
                toEmail, subject);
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
            logger.LogError(ex, "Failed to send email to {ToEmail}.", toEmail);
        }
    }
}

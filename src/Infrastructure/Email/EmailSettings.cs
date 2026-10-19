namespace Infrastructure.Email;

public class EmailSettings
{
    public const string SectionName = "EmailSettings";

    public string SmtpServer { get; set; } = "smtp.gmail.com";
    public int Port { get; set; } = 587;
    public string SenderEmail { get; set; } = "ahmedmohamed00521@gmail.com";
    public string SenderName { get; set; } = "3D Learning Platform";
    public string Password { get; set; } = string.Empty;
    public bool EnableSsl { get; set; } = true;
}

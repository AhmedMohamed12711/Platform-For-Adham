namespace Application.Payments.Models;

public class PayPalSettings
{
    public const string SectionName = "PayPalSettings";

    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string Mode { get; set; } = "Sandbox"; // "Sandbox" or "Live"
    public string Currency { get; set; } = "USD";
    public decimal EgpToUsdRate { get; set; } = 50.0m;
    public string ReturnUrl { get; set; } = "https://platformofcourses.runasp.net/api/payments/paypal/capture";
    public string CancelUrl { get; set; } = "https://platformofcourses.runasp.net/api/payments/paypal/cancel";
    public string WebhookId { get; set; } = string.Empty;

    public string BaseUrl => Mode.Equals("Live", StringComparison.OrdinalIgnoreCase)
        ? "https://api-m.paypal.com"
        : "https://api-m.sandbox.paypal.com";
}

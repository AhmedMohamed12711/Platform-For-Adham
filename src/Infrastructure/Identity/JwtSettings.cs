namespace Infrastructure.Identity;

public class JwtSettings
{
    public const string SectionName = "JwtSettings";

    public string Secret { get; set; } = "SuperSecretKeyFor3DPlatformLearningSystem2026!";
    public string Issuer { get; set; } = "3DPlatformAPI";
    public string Audience { get; set; } = "3DPlatformClient";
    public int ExpiryInMinutes { get; set; } = 15;
    public int RefreshTokenExpiryInDays { get; set; } = 7;
}


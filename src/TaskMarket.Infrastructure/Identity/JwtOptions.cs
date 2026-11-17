namespace TaskMarket.Infrastructure.Identity;

/// <summary>
/// Configuration section "Jwt". Issuer and Audience are not secret (appsettings.json);
/// SigningKey is a secret: user-secrets locally, environment variable (Jwt__SigningKey) in deployment.
/// </summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; init; } = string.Empty;
    public string Audience { get; init; } = string.Empty;
    public string SigningKey { get; init; } = string.Empty;
    public int AccessTokenMinutes { get; init; } = 15;
    public int RefreshTokenDays { get; init; } = 7;

    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(Issuer)
        && !string.IsNullOrWhiteSpace(Audience)
        && System.Text.Encoding.UTF8.GetByteCount(SigningKey) >= 32
        && AccessTokenMinutes > 0
        && RefreshTokenDays > 0;
}

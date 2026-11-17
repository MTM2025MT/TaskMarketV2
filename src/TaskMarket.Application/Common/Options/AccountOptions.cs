namespace TaskMarket.Application.Common.Options;

/// <summary>Configuration section "Account".</summary>
public sealed class AccountOptions
{
    public const string SectionName = "Account";

    /// <summary>
    /// Lifetime of the email verification token. Not in spec section 10; assumption: 24h.
    /// Used both by Identity's token provider and by the UserAccount expiry rule.
    /// </summary>
    public TimeSpan EmailConfirmationTokenLifetime { get; init; } = TimeSpan.FromHours(24);

    /// <summary>Frontend page that receives the link and posts it to /api/auth/confirm-email.</summary>
    public string ConfirmEmailUrl { get; init; } = "http://localhost:5173/confirm-email";
}

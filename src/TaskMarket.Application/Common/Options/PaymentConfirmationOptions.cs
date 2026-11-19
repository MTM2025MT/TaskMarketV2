namespace TaskMarket.Application.Common.Options;

/// <summary>Configuration section "Payments:Confirmation" (D-093). Not in spec section 10 (owner request).</summary>
public sealed class PaymentConfirmationOptions
{
    public const string SectionName = "Payments:Confirmation";

    /// <summary>When the gateway is asked about captures waiting for confirmation (Hangfire cron, UTC). Default: every hour.</summary>
    public string Cron { get; init; } = "0 * * * *";

    public bool IsValid() => !string.IsNullOrWhiteSpace(Cron);
}

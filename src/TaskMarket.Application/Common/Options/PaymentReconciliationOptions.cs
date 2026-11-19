namespace TaskMarket.Application.Common.Options;

/// <summary>Configuration section "Payments:Reconciliation" (D-087). Not in spec section 10 (owner request).</summary>
public sealed class PaymentReconciliationOptions
{
    public const string SectionName = "Payments:Reconciliation";

    /// <summary>When the daily check runs (Hangfire cron, UTC). Default: every day at 03:00.</summary>
    public string Cron { get; init; } = "0 3 * * *";

    /// <summary>
    /// Escrow states younger than this are not reported yet, so a funding that the outbox has not copied to the contract
    /// (about 10 seconds) or a gateway call still being retried is not a false alarm.
    /// </summary>
    public TimeSpan GracePeriod { get; init; } = TimeSpan.FromHours(1);

    public bool IsValid() => !string.IsNullOrWhiteSpace(Cron) && GracePeriod > TimeSpan.Zero;
}

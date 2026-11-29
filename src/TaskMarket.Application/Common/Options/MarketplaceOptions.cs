namespace TaskMarket.Application.Common.Options;

/// <summary>
/// Spec section 10. Values come from configuration section "Marketplace" only; they are placeholders and
/// must never be hard-coded.
/// </summary>
public sealed class MarketplaceOptions
{
    public const string SectionName = "Marketplace";

    public TimeSpan OfferResponseTimeout { get; init; }
    public TimeSpan BiddingWindow { get; init; }
    public TimeSpan PaymentWindow { get; init; }

    /// <summary>Not in spec section 10 (D-073): wait before repeating a gateway call whose outcome is unknown.</summary>
    public TimeSpan PaymentRetryDelay { get; init; }

    /// <summary>
    /// Not in spec section 10 (D-073, owner request, default 30): automatic retries of one capture or void whose outcome
    /// is unknown, all with the same idempotency key. After that the call is recorded as failed and an Admin is alerted.
    /// </summary>
    public int PaymentMaxRetries { get; init; }

    /// <summary>
    /// Not in spec section 10 (D-086, owner request, default 6 hours): a payment waiting for confirmation must be confirmed
    /// by ScheduledDate minus this, or the hire is cancelled.
    /// </summary>
    public TimeSpan PaymentConfirmationCutoff { get; init; }

    /// <summary>
    /// Not in spec section 10 (D-086, owner request, default 3 days): how long the gateway is asked about an unknown capture,
    /// counted from when it started waiting for confirmation. After that the Admins are alerted.
    /// </summary>
    public TimeSpan PaymentConfirmationMaxDuration { get; init; }

    public TimeSpan NoShowGracePeriod { get; init; }
    public TimeSpan AutoApproveAfter { get; init; }
    public TimeSpan DisputeWindowAfterRejection { get; init; }
    public int MaxRevisions { get; init; }
    public TimeSpan CancellationFreeBefore { get; init; }
    public decimal CancellationFeePercent { get; init; }
    public decimal PlatformFeePercent { get; init; }
    public decimal ContractorFineAmount { get; init; }
    public decimal NoShowDiscountCreditAmount { get; init; }
    public int PayoutMaxRetries { get; init; }
    public PenaltyLadderOptions PenaltyLadder { get; init; } = new();

    /// <summary>
    /// Not in spec section 10 (D-125, owner request, default 24 h): after a suspension the contractor keeps funded contracts whose
    /// ScheduledDate is within this time; later ones are cancelled with a full refund.
    /// </summary>
    public TimeSpan SuspensionKeepWindow { get; init; }

    public bool IsValid() =>
        OfferResponseTimeout > TimeSpan.Zero
        && BiddingWindow > TimeSpan.Zero
        && PaymentWindow > TimeSpan.Zero
        && PaymentRetryDelay > TimeSpan.Zero
        && PaymentMaxRetries >= 0
        && PaymentConfirmationCutoff >= TimeSpan.Zero
        && PaymentConfirmationMaxDuration > TimeSpan.Zero
        && NoShowGracePeriod > TimeSpan.Zero
        && AutoApproveAfter > TimeSpan.Zero
        && DisputeWindowAfterRejection > TimeSpan.Zero
        && MaxRevisions > 0
        && CancellationFreeBefore >= TimeSpan.Zero
        && CancellationFeePercent is >= 0 and <= 100
        && PlatformFeePercent is >= 0 and <= 100
        && ContractorFineAmount >= 0
        && NoShowDiscountCreditAmount >= 0
        && PayoutMaxRetries >= 0
        && SuspensionKeepWindow >= TimeSpan.Zero
        && PenaltyLadder.IsValid();
}

/// <summary>Penalty ladder: 1 = warning, 2..5 = fine, 6 = suspension.</summary>
public sealed class PenaltyLadderOptions
{
    public int WarningAt { get; init; }
    public int FineFrom { get; init; }
    public int FineTo { get; init; }
    public int SuspensionAt { get; init; }

    public bool IsValid() =>
        WarningAt > 0 && FineFrom > WarningAt && FineTo >= FineFrom && SuspensionAt > FineTo;
}

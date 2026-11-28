using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Finance;

public enum PayoutStatus
{
    /// <summary>A gateway payout call is in progress, or its outcome is not known yet (same key on retry, D-099).</summary>
    Paying = 1,

    /// <summary>The provider definitely refused this attempt; P20 starts the next attempt with a new key (D-099).</summary>
    Declined = 2,

    /// <summary>PlatformFeeDeducted + ContractorPaidOut. Terminal.</summary>
    PaidOut = 3,

    /// <summary>PayoutMaxRetries used up; NeedsAdmin is set and the Admins are alerted (D-088). Terminal.</summary>
    Failed = 4,
}

/// <summary>2.25 PayoutContractor -> PlatformFeeDeducted + ContractorPaidOut (both, on success).</summary>
public sealed record PlatformFeeDeducted(
    Guid PayoutId,
    Guid EscrowPaymentId,
    Guid JobContractId,
    decimal GrossAmount,
    decimal PlatformFeePercent,
    decimal PlatformFee) : DomainEvent;

/// <summary>2.25 PayoutContractor -> PlatformFeeDeducted + ContractorPaidOut (both, on success).</summary>
public sealed record ContractorPaidOut(
    Guid PayoutId,
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid ContractorAccountId,
    decimal NetAmount) : DomainEvent;

/// <summary>
/// 2.25 PayoutContractor -> ContractorPayoutFailed (triggers P20). <paramref name="Final"/> is false while retries remain:
/// P20 then starts attempt <paramref name="Attempt"/> + 1. When it is true the payout is Failed with NeedsAdmin and the
/// Admins are alerted; <paramref name="OutcomeUnknown"/> then says whether money may have moved (D-099).
/// </summary>
public sealed record ContractorPayoutFailed(
    Guid PayoutId,
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid ContractorAccountId,
    int Attempt,
    string FailureCode,
    bool Final,
    bool OutcomeUnknown) : DomainEvent;

/// <summary>
/// Payout (spec section 6): platform fee deduction, contractor payout, retries. One per escrow payment (D-099). Created
/// before the first gateway call, so the idempotency key exists first (like EscrowPayment, D-070). The key carries the
/// attempt: every retry of a call with no answer uses the same key, and a new attempt (new key) starts only after the
/// provider definitely refused (D-071, D-073). All retries count against PayoutMaxRetries (spec section 9).
/// </summary>
public sealed class Payout : AggregateRoot<Guid>
{
    public const string OutcomeUnknownCode = "payout_outcome_unknown";

    /// <summary>The reference of a payout that sent nothing because fines took it all (D-124).</summary>
    public const string NoTransferReference = "no_transfer_all_taken_by_fines";

    public Guid EscrowPaymentId { get; private set; }
    public Guid JobContractId { get; private set; }
    public Guid ContractorProfileId { get; private set; }
    public Guid ContractorAccountId { get; private set; }

    /// <summary>The released escrow amount.</summary>
    public decimal GrossAmount { get; private set; }

    /// <summary>PlatformFeePercent when the payout was created; a later configuration change does not change it (D-100).</summary>
    public decimal PlatformFeePercent { get; private set; }

    public decimal PlatformFee { get; private set; }

    /// <summary>Open fines taken from this payout (owner rule 7, D-124): after the fee, never more than is left.</summary>
    public decimal FineDeducted { get; private set; }

    /// <summary>
    /// Gross minus fee minus fines: what the contractor receives. Fee + fines + net always equal the gross amount (D-100, D-124).
    /// </summary>
    public decimal NetAmount { get; private set; }

    public PayoutStatus Status { get; private set; }

    /// <summary>Starts at 1; grows only when a new attempt follows a definite refusal.</summary>
    public int Attempt { get; private set; }

    /// <summary>Every call after the first (no answer or refused) counts here, up to PayoutMaxRetries.</summary>
    public int RetryCount { get; private set; }

    public bool NeedsAdmin { get; private set; }
    public string? GatewayReference { get; private set; }
    public string? LastFailureCode { get; private set; }
    public DateTime? PaidOutAtUtc { get; private set; }

    private Payout() { } // EF Core

    /// <summary>Spec section 5 idempotency key, per attempt (D-099).</summary>
    public string IdempotencyKey() => $"{EscrowPaymentId}:payout-{Attempt}";

    /// <summary>
    /// D-100: fee = gross × percent / 100, rounded to cents with halves away from zero. The contractor gets the rest, so no
    /// cent is lost or created.
    /// </summary>
    public static decimal CalculateFee(decimal grossAmount, decimal feePercent) =>
        Math.Round(grossAmount * feePercent / 100m, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Start of 2.25 for a released escrow. Raises no event: the outcome does. The first attempt is in progress at once.
    /// </summary>
    public static ErrorOr<Payout> Create(
        Guid escrowPaymentId,
        Guid jobContractId,
        Guid contractorProfileId,
        Guid contractorAccountId,
        decimal grossAmount,
        decimal feePercent,
        DateTime nowUtc)
    {
        if (grossAmount <= 0)
        {
            return DomainErrors.Payout.AmountMustBePositive;
        }

        if (feePercent is < 0 or > 100)
        {
            return DomainErrors.Payout.InvalidFeePercent;
        }

        var fee = CalculateFee(grossAmount, feePercent);
        var payout = new Payout
        {
            Id = Guid.NewGuid(),
            EscrowPaymentId = escrowPaymentId,
            JobContractId = jobContractId,
            ContractorProfileId = contractorProfileId,
            ContractorAccountId = contractorAccountId,
            GrossAmount = grossAmount,
            PlatformFeePercent = feePercent,
            PlatformFee = fee,
            NetAmount = grossAmount - fee,
            Status = PayoutStatus.Paying,
            Attempt = 1,
        };
        payout.MarkCreated(nowUtc);
        return payout;
    }

    /// <summary>
    /// Before calling the gateway for <paramref name="attempt"/>. Returns true when the call must be made: the attempt is in
    /// progress (resume with the same key), or it is the attempt after a refusal (a new key; counted as a retry). Returns
    /// false once the state has moved on (D-041).
    /// </summary>
    public bool BeginAttempt(int attempt, DateTime nowUtc)
    {
        if (Status == PayoutStatus.Paying && Attempt == attempt)
        {
            return true;
        }

        if (Status == PayoutStatus.Declined && attempt == Attempt + 1)
        {
            Attempt = attempt;
            RetryCount++;
            Status = PayoutStatus.Paying;
            LastFailureCode = null;
            Touch(nowUtc);
            return true;
        }

        return false;
    }

    /// <summary>
    /// D-124: takes <paramref name="amount"/> of open fines from this payout, before its first gateway call. Refused once a call
    /// was made or when it would take the payout below 0.
    /// </summary>
    public ErrorOr<Success> DeductFines(decimal amount, DateTime nowUtc)
    {
        if (amount < 0 || amount > NetAmount)
        {
            return DomainErrors.Payout.FineTooLarge;
        }

        if (Status != PayoutStatus.Paying || Attempt != 1 || RetryCount != 0)
        {
            return DomainErrors.Payout.NotWaitingForAdmin;
        }

        FineDeducted += amount;
        NetAmount -= amount;
        Touch(nowUtc);
        return Result.Success;
    }

    /// <summary>
    /// D-124: fines took everything, so nothing is sent: PlatformFeeDeducted + ContractorPaidOut (0) with no gateway call.
    /// </summary>
    public void CompleteWithoutTransfer(DateTime nowUtc)
    {
        if (NetAmount == 0m)
        {
            RecordSucceeded(Attempt, NoTransferReference, nowUtc);
        }
    }

    /// <summary>2.25 -> PlatformFeeDeducted + ContractorPaidOut. Does nothing if this attempt was already settled.</summary>
    public void RecordSucceeded(int attempt, string gatewayReference, DateTime nowUtc)
    {
        if (!IsInProgress(attempt))
        {
            return;
        }

        Status = PayoutStatus.PaidOut;
        GatewayReference = gatewayReference;
        PaidOutAtUtc = nowUtc;
        LastFailureCode = null;
        AddDomainEvent(new PlatformFeeDeducted(Id, EscrowPaymentId, JobContractId, GrossAmount, PlatformFeePercent, PlatformFee)
        {
            OccurredOnUtc = nowUtc,
        });
        AddDomainEvent(new ContractorPaidOut(Id, EscrowPaymentId, JobContractId, ContractorAccountId, NetAmount)
        {
            OccurredOnUtc = nowUtc,
        });
    }

    /// <summary>
    /// 2.25 -> ContractorPayoutFailed. While retries remain the payout waits for P20 to start the next attempt; after
    /// <paramref name="maxRetries"/> it is Failed with NeedsAdmin. Does nothing if this attempt was already settled.
    /// </summary>
    public void RecordDeclined(int attempt, string failureCode, int maxRetries, DateTime nowUtc)
    {
        if (!IsInProgress(attempt))
        {
            return;
        }

        LastFailureCode = failureCode;
        if (RetryCount < maxRetries)
        {
            Status = PayoutStatus.Declined;
            RaiseFailed(failureCode, final: false, outcomeUnknown: false, nowUtc);
            return;
        }

        Fail(failureCode, outcomeUnknown: false, nowUtc);
    }

    /// <summary>
    /// 2.25 with no answer (D-099): retry with the same key while RetryCount &lt; <paramref name="maxRetries"/>; then Failed
    /// with NeedsAdmin. Never a new key here, because the money may already have moved.
    /// </summary>
    public GatewayRetryDecision RecordOutcomeUnknown(int attempt, int maxRetries, DateTime nowUtc)
    {
        if (!IsInProgress(attempt))
        {
            return GatewayRetryDecision.NotInProgress;
        }

        if (RetryCount < maxRetries)
        {
            RetryCount++;
            Touch(nowUtc);
            return GatewayRetryDecision.Retry;
        }

        LastFailureCode = OutcomeUnknownCode;
        Fail(OutcomeUnknownCode, outcomeUnknown: true, nowUtc);
        return GatewayRetryDecision.GaveUp;
    }

    /// <summary>
    /// D-112: an Admin confirmed with the provider that the failed payout was paid after all -> PlatformFeeDeducted +
    /// ContractorPaidOut, with no gateway call. Only a Failed payout with NeedsAdmin.
    /// </summary>
    public ErrorOr<Success> RecordAdminSucceeded(string providerReference, DateTime nowUtc)
    {
        if (!IsWaitingForAdmin)
        {
            return DomainErrors.Payout.NotWaitingForAdmin;
        }

        NeedsAdmin = false;
        Status = PayoutStatus.Paying;
        RecordSucceeded(Attempt, providerReference, nowUtc);
        return Result.Success;
    }

    /// <summary>
    /// D-112: an Admin confirmed with the provider that the failed payout did not happen. The next attempt starts with a new
    /// key (attempt + 1) and a fresh retry budget; this is the only way a new key follows an unanswered call. Returns the new
    /// attempt, which the caller sends as PayoutContractor.
    /// </summary>
    public ErrorOr<int> RecordAdminDidNotHappen(DateTime nowUtc)
    {
        if (!IsWaitingForAdmin)
        {
            return DomainErrors.Payout.NotWaitingForAdmin;
        }

        NeedsAdmin = false;
        Attempt++;
        RetryCount = 0;
        Status = PayoutStatus.Paying;
        LastFailureCode = null;
        Touch(nowUtc);
        return Attempt;
    }

    /// <summary>D-109: the payout failed for good and waits for an Admin.</summary>
    public bool IsWaitingForAdmin => Status == PayoutStatus.Failed && NeedsAdmin;

    private void Fail(string failureCode, bool outcomeUnknown, DateTime nowUtc)
    {
        Status = PayoutStatus.Failed;
        NeedsAdmin = true;
        RaiseFailed(failureCode, final: true, outcomeUnknown, nowUtc);
    }

    private void RaiseFailed(string failureCode, bool final, bool outcomeUnknown, DateTime nowUtc) =>
        AddDomainEvent(new ContractorPayoutFailed(
            Id, EscrowPaymentId, JobContractId, ContractorAccountId, Attempt, failureCode, final, outcomeUnknown)
        {
            OccurredOnUtc = nowUtc,
        });

    private bool IsInProgress(int attempt) => Status == PayoutStatus.Paying && Attempt == attempt;
}

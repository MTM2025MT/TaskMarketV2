using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Finance;

public enum EscrowPaymentStatus
{
    /// <summary>
    /// A gateway authorization is in progress, or it answered "unknown" and waits for confirmation (ConfirmationStartedAtUtc
    /// set, D-094). See <see cref="EscrowPayment.IsAuthorizationUnconfirmed"/>.
    /// </summary>
    Authorizing = 1,

    /// <summary>The gateway declined the authorization; the customer can retry within the payment window.</summary>
    AuthorizationFailed = 2,

    /// <summary>PaymentMethodAuthorized: waiting for P11 to capture the funds.</summary>
    Authorized = 3,

    /// <summary>A gateway capture is in progress, or its outcome is not known yet (D-070, D-073).</summary>
    Capturing = 4,

    /// <summary>
    /// The capture definitely failed (declined, or confirmed as failed, D-086). The customer can authorize again within the
    /// payment window (D-072), after the previous hold is voided (D-083).
    /// </summary>
    FundingFailed = 5,

    /// <summary>EscrowFunded: the money is held in escrow. The only source of truth for "funded" (D-089).</summary>
    Funded = 6,

    /// <summary>A gateway void is in progress, or its outcome is not known yet (D-083).</summary>
    Voiding = 7,

    /// <summary>AuthorizationVoided: the hold of a cancelled hire was released. Terminal.</summary>
    Voided = 8,

    /// <summary>AuthorizationVoidFailed: the hold could not be released; an Admin follows up. Terminal.</summary>
    VoidFailed = 9,

    /// <summary>
    /// The capture never answered within PaymentMaxRetries (D-073). The gateway is asked for the result every hour, for
    /// up to PaymentConfirmationMaxDuration (D-086). No new payment attempt meanwhile: the money may already be taken.
    /// </summary>
    AwaitingConfirmation = 10,

    /// <summary>The capture was confirmed after the hire was cancelled; the money is being returned (D-091).</summary>
    Refunding = 11,

    /// <summary>EscrowRefunded (row 2.8): the whole amount went back to the customer. Terminal.</summary>
    Refunded = 12,

    /// <summary>EscrowRefundFailed: the refund was declined or never answered; an Admin follows up. Terminal.</summary>
    RefundFailed = 13,

    /// <summary>
    /// EscrowReleased (row 2.24): the work was approved and the money now belongs to the contractor; the Payout pays it out
    /// (D-098). Terminal: no new attempt, void or refund.
    /// </summary>
    Released = 14,

    /// <summary>
    /// 2.7 RefundEscrowMinusCancellationFee: the customer got the amount minus the cancellation fee back; the fee is the
    /// contractor's part, paid out by P20 (D-113, D-118). Terminal.
    /// </summary>
    PartiallyRefunded = 15,

    /// <summary>2.20 FreezeEscrow (P18): a dispute is open. Release and refund only from the ruling (§9, D-122).</summary>
    Frozen = 16,

    /// <summary>
    /// 2.23 SplitEscrowFunds: the customer part went back, the contractor part is paid out by P20 (owner rule 5, D-122). Terminal.
    /// </summary>
    Split = 17,
}

/// <summary>What a refund in progress returns to the customer (D-118).</summary>
public enum RefundKind
{
    /// <summary>2.8 RefundEscrowInFull: everything.</summary>
    Full = 1,

    /// <summary>2.7 RefundEscrowMinusCancellationFee: everything except the cancellation fee, which goes to the contractor.</summary>
    MinusCancellationFee = 2,

    /// <summary>2.23 SplitEscrowFunds: the customer part of a split ruling; the contractor part is paid out.</summary>
    Split = 3,
}

/// <summary>What a gateway call with an unknown outcome leads to (D-073).</summary>
public enum GatewayRetryDecision
{
    /// <summary>Repeat the same call, with the same idempotency key, after PaymentRetryDelay.</summary>
    Retry = 1,

    /// <summary>
    /// PaymentMaxRetries reached. A capture then waits for confirmation (D-086); a void or refund is recorded as failed and
    /// an Admin is alerted.
    /// </summary>
    GaveUp = 2,

    /// <summary>The call was already settled by another run; nothing to do.</summary>
    NotInProgress = 3,
}

/// <summary>What the application must do after an Admin recorded a result (D-112).</summary>
public enum AdminFollowUp
{
    None = 1,

    /// <summary>Send RefundEscrowInFull: a capture taken for a cancelled hire, or a refund started again with a new key.</summary>
    StartRefund = 2,

    /// <summary>Send VoidAuthorization: a void started again with a new key.</summary>
    StartVoid = 3,

    /// <summary>A hold was found; if the hire is cancelled send VoidAuthorization, otherwise the next attempt voids it (D-083).</summary>
    VoidHoldIfHireCancelled = 4,
}

/// <summary>
/// Escrow for one JobContract (spec section 6) and the only source of truth for money (D-089). Phase 3a covers rows 2.1
/// and 2.2, the void of D-083, and the confirmation and refund of D-086 and D-091; freeze, release and split come later.
/// Every gateway call is first recorded here (Authorizing / Capturing / Voiding / Refunding), so a call whose outcome is
/// unknown is repeated with the same idempotency key and can never be mistaken for "no money moved".
/// </summary>
public sealed class EscrowPayment : AggregateRoot<Guid>
{
    public const string VoidOutcomeUnknownCode = "void_outcome_unknown";
    public const string RefundOutcomeUnknownCode = "refund_outcome_unknown";

    /// <summary>An authorization that never answered turned out to be granted; its hold is voided, not used (D-094).</summary>
    public const string AuthorizationConfirmedLateCode = "authorization_confirmed_late";

    /// <summary>An Admin confirmed with the provider that the operation did not happen (D-112).</summary>
    public const string AdminDidNotHappenCode = "admin_confirmed_did_not_happen";

    public Guid JobContractId { get; private set; }
    public Guid CustomerAccountId { get; private set; }

    /// <summary>The agreed contract price (spec section 15).</summary>
    public decimal Amount { get; private set; }

    public EscrowPaymentStatus Status { get; private set; }

    /// <summary>Starts at 1 and grows only when a new authorization follows a definite failure (D-071).</summary>
    public int AuthorizationAttempt { get; private set; }

    /// <summary>Automatic retries of the current capture, void or refund after unknown outcomes (D-073). Reset per call.</summary>
    public int GatewayRetryCount { get; private set; }

    /// <summary>
    /// Set when only a person can settle the payment: a void or refund failed, or a capture stayed unconfirmed for
    /// PaymentConfirmationMaxDuration (D-086, D-088). Background checks stop and no new attempt is started.
    /// </summary>
    public bool NeedsAdmin { get; private set; }

    public string? GatewayAuthorizationReference { get; private set; }
    public string? GatewayCaptureReference { get; private set; }
    public string? GatewayVoidReference { get; private set; }
    public string? GatewayRefundReference { get; private set; }

    /// <summary>The gateway's code for the last failed authorization, capture, void or refund.</summary>
    public string? LastFailureCode { get; private set; }

    public DateTime? AuthorizedAtUtc { get; private set; }
    public DateTime? FundedAtUtc { get; private set; }
    public DateTime? VoidedAtUtc { get; private set; }
    public DateTime? RefundedAtUtc { get; private set; }
    public DateTime? ReleasedAtUtc { get; private set; }

    /// <summary>When the capture started waiting for confirmation (D-086); the 3-day limit counts from here.</summary>
    public DateTime? ConfirmationStartedAtUtc { get; private set; }

    /// <summary>
    /// 1, and + 1 each time an Admin records that a failed void did not happen (D-112): only then does the void get a new key.
    /// </summary>
    public int VoidAttempt { get; private set; } = 1;

    /// <summary>1, and + 1 each time an Admin records that a failed refund did not happen (D-112).</summary>
    public int RefundAttempt { get; private set; } = 1;

    /// <summary>Set when a refund starts (D-118). Null for refunds started before Phase 4b, which were always full.</summary>
    public RefundKind? RefundKind { get; private set; }

    /// <summary>What goes back to the customer. Null for refunds started before Phase 4b (then the whole amount).</summary>
    public decimal? RefundAmount { get; private set; }

    /// <summary>The contractor's part of the escrow (the cancellation fee, D-113). Refund + this part = Amount.</summary>
    public decimal? ContractorShareAmount { get; private set; }

    /// <summary>The amount the refund call returns to the customer.</summary>
    public decimal RefundAmountDue => RefundAmount ?? Amount;

    /// <summary>
    /// What P20 pays out to the contractor (before the platform fee, D-100): the whole amount once Released, the fee once
    /// PartiallyRefunded (D-118). Null in every other state: no payout may start.
    /// </summary>
    public decimal? ContractorPayoutAmount => Status switch
    {
        EscrowPaymentStatus.Released => Amount,
        EscrowPaymentStatus.PartiallyRefunded => ContractorShareAmount,
        EscrowPaymentStatus.Split => ContractorShareAmount,
        _ => null,
    };

    /// <summary>
    /// §9 / owner rule 9 (D-113): free if the customer cancelled at least <paramref name="freeBefore"/> before the scheduled
    /// date; otherwise <paramref name="feePercent"/> of the amount, rounded to cents with halves away from zero (D-100).
    /// </summary>
    public static decimal CancellationFee(
        decimal amount, DateTime cancelledAtUtc, DateTime scheduledDateUtc, TimeSpan freeBefore, decimal feePercent) =>
        scheduledDateUtc - cancelledAtUtc >= freeBefore
            ? 0m
            : Math.Round(amount * feePercent / 100m, 2, MidpointRounding.AwayFromZero);

    private EscrowPayment() { } // EF Core

    /// <summary>Spec section 5 idempotency key, per authorization attempt (D-071).</summary>
    public string AuthorizationIdempotencyKey() => $"{Id}:authorize-{AuthorizationAttempt}";

    /// <summary>
    /// Spec section 5 idempotency key; one capture belongs to one authorization attempt (D-071). Every automatic retry
    /// and every status check of that capture uses this same key; only a new customer attempt changes it (D-073, D-086).
    /// </summary>
    public string CaptureIdempotencyKey() => $"{Id}:capture-{AuthorizationAttempt}";

    /// <summary>
    /// Spec section 5 idempotency key for releasing the hold of the current attempt (D-083). After an Admin recorded that a
    /// failed void did not happen, the next void gets <c>void-{attempt}-{n}</c> (D-112).
    /// </summary>
    public string VoidIdempotencyKey() =>
        VoidAttempt <= 1 ? $"{Id}:void-{AuthorizationAttempt}" : $"{Id}:void-{AuthorizationAttempt}-{VoidAttempt}";

    /// <summary>
    /// Spec section 5 idempotency key for refunding the capture of the current attempt (D-091). After an Admin recorded that
    /// a failed refund did not happen, the next refund gets <c>refund-{attempt}-{n}</c> (D-112).
    /// </summary>
    public string RefundIdempotencyKey() =>
        RefundAttempt <= 1 ? $"{Id}:refund-{AuthorizationAttempt}" : $"{Id}:refund-{AuthorizationAttempt}-{RefundAttempt}";

    /// <summary>
    /// D-109: the operation an Admin must settle, or null when the payment does not need an Admin. An authorization or capture
    /// that stayed unknown for PaymentConfirmationMaxDuration, or a void or refund that failed for good.
    /// </summary>
    public PaymentOperation? StuckOperation => !NeedsAdmin
        ? null
        : Status switch
        {
            EscrowPaymentStatus.Authorizing => PaymentOperation.Authorize,
            EscrowPaymentStatus.AwaitingConfirmation => PaymentOperation.Capture,
            EscrowPaymentStatus.VoidFailed => PaymentOperation.Void,
            EscrowPaymentStatus.RefundFailed => PaymentOperation.Refund,
            _ => null,
        };

    /// <summary>The idempotency key of <see cref="StuckOperation"/>: the key the Admin checks with the provider (D-111).</summary>
    public string? StuckOperationKey() => StuckOperation switch
    {
        PaymentOperation.Authorize => AuthorizationIdempotencyKey(),
        PaymentOperation.Capture => CaptureIdempotencyKey(),
        PaymentOperation.Void => VoidIdempotencyKey(),
        PaymentOperation.Refund => RefundIdempotencyKey(),
        _ => null,
    };

    /// <summary>
    /// True when the customer's previous authorization still holds money and must be voided first (D-083): a capture
    /// failed, or an authorization that never answered was later found to be granted (D-094).
    /// </summary>
    public bool HasHoldToVoidBeforeNewAttempt =>
        Status is EscrowPaymentStatus.FundingFailed or EscrowPaymentStatus.AuthorizationFailed
        && GatewayAuthorizationReference is not null;

    /// <summary>
    /// The authorization call of the current attempt answered "unknown" (D-094). The gateway is asked about it in the
    /// background, like a capture waiting for confirmation (D-086). A plain <c>Authorizing</c> without this is a call
    /// still in flight.
    /// </summary>
    public bool IsAuthorizationUnconfirmed =>
        Status == EscrowPaymentStatus.Authorizing && ConfirmationStartedAtUtc is not null;

    /// <summary>A capture or an authorization waits for confirmation (D-086, D-094); the hire waits for the deadline.</summary>
    public bool IsAwaitingConfirmation => Status == EscrowPaymentStatus.AwaitingConfirmation || IsAuthorizationUnconfirmed;

    /// <summary>First AuthorizePaymentMethod of a contract (D-070). Raises no event: the outcome does.</summary>
    public static ErrorOr<EscrowPayment> Open(Guid jobContractId, Guid customerAccountId, decimal amount, DateTime nowUtc)
    {
        if (amount <= 0)
        {
            return DomainErrors.EscrowPayment.AmountMustBePositive;
        }

        var payment = new EscrowPayment
        {
            Id = Guid.NewGuid(),
            JobContractId = jobContractId,
            CustomerAccountId = customerAccountId,
            Amount = amount,
            Status = EscrowPaymentStatus.Authorizing,
            AuthorizationAttempt = 1,
        };
        payment.MarkCreated(nowUtc);
        return payment;
    }

    /// <summary>
    /// Next AuthorizePaymentMethod. Resumes an attempt with an unknown outcome (same key), or starts a new attempt after a
    /// definite failure. Refused once authorized, while a capture waits for confirmation (D-086), and while the previous
    /// authorization still holds money (it must be voided first, D-083).
    /// </summary>
    public ErrorOr<Success> BeginAuthorization(DateTime nowUtc)
    {
        if (NeedsAdmin)
        {
            return DomainErrors.EscrowPayment.PaymentUnderReview;
        }

        if (HasHoldToVoidBeforeNewAttempt)
        {
            return DomainErrors.EscrowPayment.PreviousHoldNotReleased;
        }

        switch (Status)
        {
            case EscrowPaymentStatus.Authorizing when ConfirmationStartedAtUtc is not null:
                return DomainErrors.EscrowPayment.PaymentBeingConfirmed; // resolve it with the status check first (D-094)

            case EscrowPaymentStatus.Authorizing:
                return Result.Success;

            case EscrowPaymentStatus.AuthorizationFailed:
            case EscrowPaymentStatus.FundingFailed:
                Status = EscrowPaymentStatus.Authorizing;
                AuthorizationAttempt++;
                GatewayAuthorizationReference = null;
                AuthorizedAtUtc = null;
                LastFailureCode = null;
                ConfirmationStartedAtUtc = null;
                Touch(nowUtc);
                return Result.Success;

            case EscrowPaymentStatus.AwaitingConfirmation:
                return DomainErrors.EscrowPayment.PaymentBeingConfirmed;

            case EscrowPaymentStatus.Voiding:
            case EscrowPaymentStatus.Voided:
            case EscrowPaymentStatus.VoidFailed:
            case EscrowPaymentStatus.Refunding:
            case EscrowPaymentStatus.Refunded:
            case EscrowPaymentStatus.RefundFailed:
            case EscrowPaymentStatus.PartiallyRefunded:
            case EscrowPaymentStatus.Frozen:
            case EscrowPaymentStatus.Split:
                return DomainErrors.EscrowPayment.Closed;

            case EscrowPaymentStatus.Released:
                return DomainErrors.EscrowPayment.AlreadyReleased;

            default:
                return DomainErrors.EscrowPayment.AlreadyAuthorized;
        }
    }

    /// <summary>
    /// D-083: the hold of the failed attempt was voided before a new attempt starts, so the customer never has two holds.
    /// Raises AuthorizationVoided for that attempt. Does nothing if there is no such hold.
    /// </summary>
    public void RecordPreviousAuthorizationVoided(string gatewayReference, DateTime nowUtc)
    {
        if (!HasHoldToVoidBeforeNewAttempt)
        {
            return;
        }

        GatewayAuthorizationReference = null;
        GatewayVoidReference = gatewayReference;
        VoidedAtUtc = nowUtc;
        AddDomainEvent(new AuthorizationVoided(Id, JobContractId, CustomerAccountId, AuthorizationAttempt)
        {
            OccurredOnUtc = nowUtc,
        });
    }

    /// <summary>2.1 -> PaymentMethodAuthorized. Does nothing if this attempt was already settled.</summary>
    public void RecordAuthorizationSucceeded(int attempt, string gatewayReference, DateTime nowUtc)
    {
        if (!IsInProgress(EscrowPaymentStatus.Authorizing, attempt) || ConfirmationStartedAtUtc is not null)
        {
            return; // an unconfirmed authorization is settled only by the status check (D-094)
        }

        Status = EscrowPaymentStatus.Authorized;
        GatewayAuthorizationReference = gatewayReference;
        AuthorizedAtUtc = nowUtc;
        AddDomainEvent(new PaymentMethodAuthorized(Id, JobContractId, CustomerAccountId, Amount, attempt)
        {
            OccurredOnUtc = nowUtc,
        });
    }

    /// <summary>2.1 -> PaymentAuthorizationFailed. Does nothing if this attempt was already settled.</summary>
    public void RecordAuthorizationDeclined(int attempt, string failureCode, DateTime nowUtc)
    {
        if (IsInProgress(EscrowPaymentStatus.Authorizing, attempt) && ConfirmationStartedAtUtc is null)
        {
            FailAuthorization(failureCode, confirmedLater: false, nowUtc);
        }
    }

    /// <summary>
    /// 2.1 with no answer from the provider (D-094). The attempt starts waiting for confirmation: EscrowAwaitingConfirmation
    /// lets the hire wait for the confirmation deadline, and the hourly job asks the gateway about the authorization's key.
    /// Also used by that job for an authorization left in flight (for example after a crash). Does nothing twice.
    /// </summary>
    public void RecordAuthorizationOutcomeUnknown(int attempt, DateTime nowUtc)
    {
        if (!IsInProgress(EscrowPaymentStatus.Authorizing, attempt) || ConfirmationStartedAtUtc is not null)
        {
            return;
        }

        ConfirmationStartedAtUtc = nowUtc;
        Touch(nowUtc);
        AddDomainEvent(new EscrowAwaitingConfirmation(Id, JobContractId, CustomerAccountId, attempt) { OccurredOnUtc = nowUtc });
    }

    /// <summary>
    /// D-094: the gateway says the unconfirmed authorization was granted. The hold is not used: the attempt counts as failed
    /// (PaymentAuthorizationFailed) and its hold must be voided before any new attempt (D-083). <paramref name="confirmedLater"/>
    /// is true when the background job found it, so the customer is told to pay again.
    /// </summary>
    public void RecordAuthorizationConfirmedSucceeded(string gatewayReference, bool confirmedLater, DateTime nowUtc)
    {
        if (!IsAuthorizationUnconfirmed || NeedsAdmin)
        {
            return;
        }

        GatewayAuthorizationReference = gatewayReference;
        FailAuthorization(AuthorizationConfirmedLateCode, confirmedLater, nowUtc);
    }

    /// <summary>D-094: the gateway says the unconfirmed authorization did not happen. A new attempt may start.</summary>
    public void RecordAuthorizationConfirmedFailed(string failureCode, bool confirmedLater, DateTime nowUtc)
    {
        if (IsAuthorizationUnconfirmed && !NeedsAdmin)
        {
            FailAuthorization(failureCode, confirmedLater, nowUtc);
        }
    }

    /// <summary>
    /// Start of 2.2 CaptureEscrowFunds. Rule: only after PaymentMethodAuthorized. A capture of the same attempt whose
    /// outcome is unknown may be resumed (same key, retry count kept).
    /// </summary>
    public ErrorOr<Success> BeginCapture(int attempt, DateTime nowUtc)
    {
        if (IsInProgress(EscrowPaymentStatus.Capturing, attempt))
        {
            return Result.Success;
        }

        if (!IsInProgress(EscrowPaymentStatus.Authorized, attempt))
        {
            return DomainErrors.EscrowPayment.NotAuthorized;
        }

        Status = EscrowPaymentStatus.Capturing;
        GatewayRetryCount = 0;
        Touch(nowUtc);
        return Result.Success;
    }

    /// <summary>2.2 -> EscrowFunded. Does nothing if this capture was already settled.</summary>
    public void RecordCaptureSucceeded(int attempt, string gatewayReference, DateTime nowUtc)
    {
        if (IsInProgress(EscrowPaymentStatus.Capturing, attempt))
        {
            MarkFunded(gatewayReference, nowUtc);
        }
    }

    /// <summary>2.2 -> EscrowFundingFailed. Does nothing if this capture was already settled.</summary>
    public void RecordCaptureDeclined(int attempt, string failureCode, DateTime nowUtc)
    {
        if (IsInProgress(EscrowPaymentStatus.Capturing, attempt))
        {
            FailFunding(failureCode, nowUtc);
        }
    }

    /// <summary>
    /// 2.2 with no answer from the provider (D-073). Up to <paramref name="maxRetries"/> automatic retries, all with the
    /// same key. After that the capture waits for confirmation (D-086): EscrowAwaitingConfirmation is raised, the gateway
    /// is asked for the result in the background, and no new attempt can start meanwhile.
    /// </summary>
    public GatewayRetryDecision RecordCaptureOutcomeUnknown(int attempt, int maxRetries, DateTime nowUtc)
    {
        if (!IsInProgress(EscrowPaymentStatus.Capturing, attempt))
        {
            return GatewayRetryDecision.NotInProgress;
        }

        if (GatewayRetryCount < maxRetries)
        {
            GatewayRetryCount++;
            Touch(nowUtc);
            return GatewayRetryDecision.Retry;
        }

        Status = EscrowPaymentStatus.AwaitingConfirmation;
        ConfirmationStartedAtUtc = nowUtc;
        AddDomainEvent(new EscrowAwaitingConfirmation(Id, JobContractId, CustomerAccountId, attempt) { OccurredOnUtc = nowUtc });
        return GatewayRetryDecision.GaveUp;
    }

    /// <summary>
    /// D-086: the gateway confirms the capture was taken. While the hire is still active the escrow becomes Funded and the
    /// normal EscrowFunded flow continues. If the hire was cancelled meanwhile, the money must go back: the escrow moves to
    /// Refunding and the caller starts RefundEscrowInFull (D-091). Returns true when a refund is needed.
    /// </summary>
    public bool RecordCaptureConfirmed(string gatewayReference, bool hireStillActive, DateTime nowUtc)
    {
        if (Status != EscrowPaymentStatus.AwaitingConfirmation || NeedsAdmin)
        {
            return false;
        }

        if (hireStillActive)
        {
            MarkFunded(gatewayReference, nowUtc);
            return false;
        }

        GatewayCaptureReference = gatewayReference;
        StartRefund(Finance.RefundKind.Full, Amount, nowUtc);
        return true;
    }

    /// <summary>
    /// Start of 2.8 RefundEscrowInFull for a funded escrow (P14: contractor cancel or no-show, D-113, D-114). Returns true when
    /// the gateway must be called: the refund was started now, or a refund in progress is resumed with the same key. Returns
    /// false once the money is back. Refused unless the escrow belongs to <paramref name="jobContractId"/> and is Funded
    /// without NeedsAdmin: the escrow is the source of truth (D-089).
    /// </summary>
    public ErrorOr<bool> BeginFullRefund(Guid jobContractId, DateTime nowUtc, bool fromDisputeRuling = false) =>
        BeginRefund(jobContractId, nowUtc, fromDisputeRuling, () => (Finance.RefundKind.Full, Amount));

    /// <summary>
    /// Start of 2.23 SplitEscrowFunds (P21, owner rule 5, D-122): contractor part = round(amount × percent / 100, 2, half away
    /// from zero), customer part = amount − contractor part, so they always add up (item N). The customer part is refunded; a
    /// customer part of 0.00 needs no gateway call and the escrow is Split at once. Allowed from Funded or Frozen (a ruling).
    /// </summary>
    public ErrorOr<bool> BeginSplit(Guid jobContractId, int contractorPercent, DateTime nowUtc)
    {
        var contractorPart = SplitContractorPart(Amount, contractorPercent);
        var begun = BeginRefund(jobContractId, nowUtc, fromDisputeRuling: true, () => (Finance.RefundKind.Split, Amount - contractorPart));
        if (begun.IsError || !begun.Value || RefundAmountDue != 0m)
        {
            return begun;
        }

        CompleteRefund(gatewayReference: null, nowUtc);
        return false;
    }

    /// <summary>Owner rule 5: the contractor part of a split, rounded like the platform fee (D-100).</summary>
    public static decimal SplitContractorPart(decimal amount, int contractorPercent) =>
        Math.Round(amount * contractorPercent / 100m, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// 2.20 System FreezeEscrow -> EscrowFrozen (P18). Only a Funded escrow without NeedsAdmin is frozen; already Frozen: nothing.
    /// Returns false when nothing changed.
    /// </summary>
    public ErrorOr<bool> Freeze(Guid jobContractId, DateTime nowUtc)
    {
        if (JobContractId != jobContractId)
        {
            return DomainErrors.EscrowPayment.OfAnotherContract;
        }

        if (Status == EscrowPaymentStatus.Frozen)
        {
            return false;
        }

        if (Status != EscrowPaymentStatus.Funded || NeedsAdmin)
        {
            return DomainErrors.EscrowPayment.NotFunded;
        }

        Status = EscrowPaymentStatus.Frozen;
        AddDomainEvent(new EscrowFrozen(Id, JobContractId, CustomerAccountId, Amount) { OccurredOnUtc = nowUtc });
        return true;
    }

    /// <summary>
    /// Start of 2.7 RefundEscrowMinusCancellationFee (P13, D-113). The fee comes from the cancel time, not from when this runs
    /// (item E). A fee of 0 is a plain full refund. When the fee is the whole amount, nothing is refunded and the escrow is
    /// PartiallyRefunded at once (no gateway call). Same rules as <see cref="BeginFullRefund"/> otherwise.
    /// </summary>
    public ErrorOr<bool> BeginRefundMinusCancellationFee(
        Guid jobContractId,
        DateTime cancelledAtUtc,
        DateTime scheduledDateUtc,
        TimeSpan freeBefore,
        decimal feePercent,
        DateTime nowUtc)
    {
        var fee = CancellationFee(Amount, cancelledAtUtc, scheduledDateUtc, freeBefore, feePercent);
        var begun = BeginRefund(jobContractId, nowUtc, fromDisputeRuling: false, () => fee == 0m
            ? (Finance.RefundKind.Full, Amount)
            : (Finance.RefundKind.MinusCancellationFee, Amount - fee));
        if (begun.IsError || !begun.Value || RefundAmountDue != 0m)
        {
            return begun;
        }

        CompleteRefund(gatewayReference: null, nowUtc); // the fee is everything: nothing to send back
        return false;
    }

    private ErrorOr<bool> BeginRefund(
        Guid jobContractId, DateTime nowUtc, bool fromDisputeRuling, Func<(RefundKind Kind, decimal Refund)> plan)
    {
        if (JobContractId != jobContractId)
        {
            return DomainErrors.EscrowPayment.OfAnotherContract;
        }

        switch (Status)
        {
            case EscrowPaymentStatus.Refunding:
                return true; // resume with the same key
            case EscrowPaymentStatus.Refunded or EscrowPaymentStatus.PartiallyRefunded or EscrowPaymentStatus.Split:
                return false; // already done
            case EscrowPaymentStatus.Funded when !NeedsAdmin:
            case EscrowPaymentStatus.Frozen when fromDisputeRuling && !NeedsAdmin:
                var (kind, refund) = plan();
                StartRefund(kind, refund, nowUtc);
                return true;
            case EscrowPaymentStatus.Frozen:
                return DomainErrors.EscrowPayment.Frozen; // §9: only a dispute ruling may move frozen money
            default:
                return DomainErrors.EscrowPayment.NotFunded;
        }
    }

    private void StartRefund(RefundKind kind, decimal refund, DateTime nowUtc)
    {
        Status = EscrowPaymentStatus.Refunding;
        RefundKind = kind;
        RefundAmount = refund;
        ContractorShareAmount = Amount - refund;
        GatewayRetryCount = 0;
        Touch(nowUtc);
    }

    /// <summary>D-086: the gateway confirms the capture failed -> EscrowFundingFailed; the payment is unlocked.</summary>
    public void RecordCaptureConfirmedFailed(string failureCode, DateTime nowUtc)
    {
        if (Status == EscrowPaymentStatus.AwaitingConfirmation && !NeedsAdmin)
        {
            FailFunding(failureCode, nowUtc);
        }
    }

    /// <summary>
    /// D-086, D-094: the gateway still gives no result about the capture or authorization waiting for confirmation. After
    /// <paramref name="maxDuration"/> since the confirmation started the background checks stop, NeedsAdmin is set and
    /// EscrowConfirmationTimedOut alerts the Admins. Returns true then.
    /// </summary>
    public bool RecordConfirmationStillUnknown(TimeSpan maxDuration, DateTime nowUtc)
    {
        if (!IsAwaitingConfirmation || NeedsAdmin || nowUtc < ConfirmationStartedAtUtc + maxDuration)
        {
            return false;
        }

        NeedsAdmin = true;
        AddDomainEvent(new EscrowConfirmationTimedOut(Id, JobContractId, CustomerAccountId, AuthorizationAttempt)
        {
            OccurredOnUtc = nowUtc,
        });
        return true;
    }

    /// <summary>
    /// The refund call succeeded. 2.8 -> EscrowRefunded; 2.7 -> CancellationFeeCharged + EscrowPartiallyRefunded (both, the fee
    /// is then paid out to the contractor by P20, D-118). Does nothing if the refund was already settled.
    /// </summary>
    public void RecordRefundSucceeded(string gatewayReference, DateTime nowUtc)
    {
        if (Status == EscrowPaymentStatus.Refunding)
        {
            CompleteRefund(gatewayReference, nowUtc);
        }
    }

    private void CompleteRefund(string? gatewayReference, DateTime nowUtc)
    {
        GatewayRefundReference = gatewayReference;
        RefundedAtUtc = nowUtc;
        if (RefundKind == Finance.RefundKind.Split)
        {
            Status = EscrowPaymentStatus.Split;
            AddDomainEvent(new EscrowSplit(Id, JobContractId, CustomerAccountId, RefundAmountDue, ContractorShareAmount!.Value)
            {
                OccurredOnUtc = nowUtc,
            });
            return;
        }

        if (RefundKind == Finance.RefundKind.MinusCancellationFee)
        {
            Status = EscrowPaymentStatus.PartiallyRefunded;
            AddDomainEvent(new CancellationFeeCharged(Id, JobContractId, CustomerAccountId, ContractorShareAmount!.Value)
            {
                OccurredOnUtc = nowUtc,
            });
            AddDomainEvent(new EscrowPartiallyRefunded(Id, JobContractId, CustomerAccountId, RefundAmountDue, ContractorShareAmount.Value)
            {
                OccurredOnUtc = nowUtc,
            });
            return;
        }

        Status = EscrowPaymentStatus.Refunded;
        AddDomainEvent(new EscrowRefunded(Id, JobContractId, CustomerAccountId, Amount) { OccurredOnUtc = nowUtc });
    }

    /// <summary>RefundEscrowInFull declined -> EscrowRefundFailed, NeedsAdmin (D-091).</summary>
    public void RecordRefundDeclined(string failureCode, DateTime nowUtc)
    {
        if (Status == EscrowPaymentStatus.Refunding)
        {
            FailRefund(failureCode, outcomeUnknown: false, nowUtc);
        }
    }

    /// <summary>RefundEscrowInFull with no answer: same retry rule as the capture (D-073), then EscrowRefundFailed.</summary>
    public GatewayRetryDecision RecordRefundOutcomeUnknown(int maxRetries, DateTime nowUtc)
    {
        if (Status != EscrowPaymentStatus.Refunding)
        {
            return GatewayRetryDecision.NotInProgress;
        }

        if (GatewayRetryCount < maxRetries)
        {
            GatewayRetryCount++;
            Touch(nowUtc);
            return GatewayRetryDecision.Retry;
        }

        FailRefund(RefundOutcomeUnknownCode, outcomeUnknown: true, nowUtc);
        return GatewayRetryDecision.GaveUp;
    }

    /// <summary>
    /// Start of VoidAuthorization after the hire was cancelled (D-083). Returns true when the gateway must be called.
    /// Only an authorization that was granted, never captured and not voided yet is voided. A capture or an authorization
    /// still waiting for confirmation is left alone: the hourly confirmation job decides and voids or refunds when the
    /// result is known (D-086, D-094).
    /// </summary>
    public bool BeginVoid(DateTime nowUtc)
    {
        switch (Status)
        {
            case EscrowPaymentStatus.Voiding:
                return true;

            case EscrowPaymentStatus.Authorized:
            case EscrowPaymentStatus.FundingFailed or EscrowPaymentStatus.AuthorizationFailed
                when !NeedsAdmin && GatewayAuthorizationReference is not null:
                Status = EscrowPaymentStatus.Voiding;
                GatewayRetryCount = 0;
                Touch(nowUtc);
                return true;

            default:
                return false;
        }
    }

    /// <summary>VoidAuthorization -> AuthorizationVoided. Does nothing if the void was already settled.</summary>
    public void RecordVoidSucceeded(string gatewayReference, DateTime nowUtc)
    {
        if (Status != EscrowPaymentStatus.Voiding)
        {
            return;
        }

        Status = EscrowPaymentStatus.Voided;
        GatewayVoidReference = gatewayReference;
        VoidedAtUtc = nowUtc;
        AddDomainEvent(new AuthorizationVoided(Id, JobContractId, CustomerAccountId, AuthorizationAttempt)
        {
            OccurredOnUtc = nowUtc,
        });
    }

    /// <summary>VoidAuthorization -> AuthorizationVoidFailed. Does nothing if the void was already settled.</summary>
    public void RecordVoidDeclined(string failureCode, DateTime nowUtc)
    {
        if (Status == EscrowPaymentStatus.Voiding)
        {
            FailVoid(failureCode, outcomeUnknown: false, nowUtc);
        }
    }

    /// <summary>VoidAuthorization with no answer from the provider: same retry rule as the capture (D-073).</summary>
    public GatewayRetryDecision RecordVoidOutcomeUnknown(int maxRetries, DateTime nowUtc)
    {
        if (Status != EscrowPaymentStatus.Voiding)
        {
            return GatewayRetryDecision.NotInProgress;
        }

        if (GatewayRetryCount < maxRetries)
        {
            GatewayRetryCount++;
            Touch(nowUtc);
            return GatewayRetryDecision.Retry;
        }

        FailVoid(VoidOutcomeUnknownCode, outcomeUnknown: true, nowUtc);
        return GatewayRetryDecision.GaveUp;
    }

    /// <summary>
    /// 2.24 System ReleaseEscrowFunds -> EscrowReleased (sent by P19 after the work was approved, D-098). The escrow is the
    /// source of truth (D-089): it must belong to <paramref name="jobContractId"/>, be Funded, not need an Admin, and hold
    /// exactly <paramref name="contractPrice"/>. Already released: does nothing. No gateway call: the money stays with the
    /// provider until PayoutContractor pays the contractor.
    /// </summary>
    public ErrorOr<Success> Release(Guid jobContractId, decimal contractPrice, DateTime nowUtc, bool fromDisputeRuling = false)
    {
        if (JobContractId != jobContractId)
        {
            return DomainErrors.EscrowPayment.OfAnotherContract;
        }

        if (Status == EscrowPaymentStatus.Released)
        {
            return Result.Success;
        }

        if (Status == EscrowPaymentStatus.Frozen && !fromDisputeRuling)
        {
            return DomainErrors.EscrowPayment.Frozen; // §9: only a dispute ruling may release frozen money
        }

        if (Status is not (EscrowPaymentStatus.Funded or EscrowPaymentStatus.Frozen) || NeedsAdmin)
        {
            return DomainErrors.EscrowPayment.NotFunded;
        }

        if (Amount != contractPrice)
        {
            return DomainErrors.EscrowPayment.AmountMismatch;
        }

        Status = EscrowPaymentStatus.Released;
        ReleasedAtUtc = nowUtc;
        AddDomainEvent(new EscrowReleased(Id, JobContractId, CustomerAccountId, Amount) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// D-112: an Admin confirmed with the provider that the stuck operation succeeded. The normal success step of that
    /// operation runs (no gateway call), and NeedsAdmin is cleared. <paramref name="hireStillActive"/> matters for a capture
    /// only: taken for a cancelled hire, the money is refunded (D-091). Refused unless an Admin is needed.
    /// </summary>
    public ErrorOr<AdminFollowUp> RecordAdminSucceeded(string providerReference, bool hireStillActive, DateTime nowUtc)
    {
        if (StuckOperation is not { } operation)
        {
            return DomainErrors.EscrowPayment.NotWaitingForAdmin;
        }

        NeedsAdmin = false;
        switch (operation)
        {
            case PaymentOperation.Authorize:
                // D-094: a hold found late is never used; it must be voided before a new attempt (D-083).
                RecordAuthorizationConfirmedSucceeded(providerReference, confirmedLater: true, nowUtc);
                return AdminFollowUp.VoidHoldIfHireCancelled;

            case PaymentOperation.Capture:
                return RecordCaptureConfirmed(providerReference, hireStillActive, nowUtc)
                    ? AdminFollowUp.StartRefund
                    : AdminFollowUp.None;

            case PaymentOperation.Void:
                Status = EscrowPaymentStatus.Voiding;
                RecordVoidSucceeded(providerReference, nowUtc);
                LastFailureCode = null;
                return AdminFollowUp.None;

            default:
                Status = EscrowPaymentStatus.Refunding;
                RecordRefundSucceeded(providerReference, nowUtc);
                LastFailureCode = null;
                return AdminFollowUp.None;
        }
    }

    /// <summary>
    /// D-112: an Admin confirmed with the provider that the stuck operation did not happen. An authorization or capture
    /// fails as if the gateway had said so (the customer may pay again with a new attempt). A void or refund is started once
    /// more with a new key (<c>-2</c>, <c>-3</c>, ...); this is the only way such a key changes. NeedsAdmin is cleared.
    /// </summary>
    public ErrorOr<AdminFollowUp> RecordAdminDidNotHappen(DateTime nowUtc)
    {
        if (StuckOperation is not { } operation)
        {
            return DomainErrors.EscrowPayment.NotWaitingForAdmin;
        }

        NeedsAdmin = false;
        switch (operation)
        {
            case PaymentOperation.Authorize:
                RecordAuthorizationConfirmedFailed(AdminDidNotHappenCode, confirmedLater: true, nowUtc);
                return AdminFollowUp.None;

            case PaymentOperation.Capture:
                RecordCaptureConfirmedFailed(AdminDidNotHappenCode, nowUtc);
                return AdminFollowUp.None;

            case PaymentOperation.Void:
                VoidAttempt++;
                Status = EscrowPaymentStatus.Voiding;
                GatewayRetryCount = 0;
                LastFailureCode = null;
                Touch(nowUtc);
                return AdminFollowUp.StartVoid;

            default:
                RefundAttempt++;
                Status = EscrowPaymentStatus.Refunding;
                GatewayRetryCount = 0;
                LastFailureCode = null;
                Touch(nowUtc);
                return AdminFollowUp.StartRefund;
        }
    }

    private void MarkFunded(string gatewayReference, DateTime nowUtc)
    {
        Status = EscrowPaymentStatus.Funded;
        GatewayCaptureReference = gatewayReference;
        FundedAtUtc = nowUtc;
        LastFailureCode = null;
        AddDomainEvent(new EscrowFunded(Id, JobContractId, CustomerAccountId, Amount) { OccurredOnUtc = nowUtc });
    }

    private void FailAuthorization(string failureCode, bool confirmedLater, DateTime nowUtc)
    {
        Status = EscrowPaymentStatus.AuthorizationFailed;
        LastFailureCode = failureCode;
        AddDomainEvent(new PaymentAuthorizationFailed(
            Id, JobContractId, CustomerAccountId, AuthorizationAttempt, failureCode, confirmedLater)
        {
            OccurredOnUtc = nowUtc,
        });
    }

    private void FailFunding(string failureCode, DateTime nowUtc)
    {
        Status = EscrowPaymentStatus.FundingFailed;
        LastFailureCode = failureCode;
        AddDomainEvent(new EscrowFundingFailed(Id, JobContractId, CustomerAccountId, AuthorizationAttempt, failureCode)
        {
            OccurredOnUtc = nowUtc,
        });
    }

    private void FailVoid(string failureCode, bool outcomeUnknown, DateTime nowUtc)
    {
        Status = EscrowPaymentStatus.VoidFailed;
        NeedsAdmin = true;
        LastFailureCode = failureCode;
        AddDomainEvent(new AuthorizationVoidFailed(
            Id, JobContractId, CustomerAccountId, AuthorizationAttempt, failureCode, outcomeUnknown)
        {
            OccurredOnUtc = nowUtc,
        });
    }

    private void FailRefund(string failureCode, bool outcomeUnknown, DateTime nowUtc)
    {
        Status = EscrowPaymentStatus.RefundFailed;
        NeedsAdmin = true;
        LastFailureCode = failureCode;
        AddDomainEvent(new EscrowRefundFailed(Id, JobContractId, CustomerAccountId, RefundAmountDue, failureCode, outcomeUnknown)
        {
            OccurredOnUtc = nowUtc,
        });
    }

    private bool IsInProgress(EscrowPaymentStatus status, int attempt) =>
        Status == status && AuthorizationAttempt == attempt;
}

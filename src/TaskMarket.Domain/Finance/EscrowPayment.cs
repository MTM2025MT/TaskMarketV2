using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Finance;

public enum EscrowPaymentStatus
{
    /// <summary>A gateway authorization is in progress, or its outcome is not known yet (D-070, D-073).</summary>
    Authorizing = 1,

    /// <summary>The gateway declined the authorization; the customer can retry within the payment window.</summary>
    AuthorizationFailed = 2,

    /// <summary>PaymentMethodAuthorized: waiting for P11 to capture the funds.</summary>
    Authorized = 3,

    /// <summary>A gateway capture is in progress, or its outcome is not known yet (D-070, D-073).</summary>
    Capturing = 4,

    /// <summary>
    /// The capture failed. After a definite decline the customer can authorize again within the payment window (D-072).
    /// After PaymentMaxRetries unknown outcomes <see cref="EscrowPayment.NeedsAdmin"/> is set instead (D-073).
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
}

/// <summary>What a gateway call with an unknown outcome leads to (D-073).</summary>
public enum GatewayRetryDecision
{
    /// <summary>Repeat the same call, with the same idempotency key, after PaymentRetryDelay.</summary>
    Retry = 1,

    /// <summary>PaymentMaxRetries reached: the call is recorded as failed and an Admin is alerted.</summary>
    GaveUp = 2,

    /// <summary>The call was already settled by another run; nothing to do.</summary>
    NotInProgress = 3,
}

/// <summary>
/// Escrow for one JobContract (spec section 6) and the only source of truth for money (D-089). Phase 3a covers rows 2.1
/// and 2.2 and the void of D-083; freeze, refund, release and split come in later phases. Every gateway call is first
/// recorded here (Authorizing / Capturing / Voiding), so a call whose outcome is unknown is repeated with the same
/// idempotency key and can never be mistaken for "no money moved".
/// </summary>
public sealed class EscrowPayment : AggregateRoot<Guid>
{
    public const string CaptureOutcomeUnknownCode = "capture_outcome_unknown";
    public const string VoidOutcomeUnknownCode = "void_outcome_unknown";
    public const string AuthorizationOutcomeUnknownCode = "authorization_outcome_unknown";

    public Guid JobContractId { get; private set; }
    public Guid CustomerAccountId { get; private set; }

    /// <summary>The agreed contract price (spec section 15).</summary>
    public decimal Amount { get; private set; }

    public EscrowPaymentStatus Status { get; private set; }

    /// <summary>Starts at 1 and grows only when a new authorization follows a definite failure (D-071).</summary>
    public int AuthorizationAttempt { get; private set; }

    /// <summary>Automatic retries of the current capture or void after unknown outcomes (D-073). Reset when a new call starts.</summary>
    public int GatewayRetryCount { get; private set; }

    /// <summary>
    /// Set when the money may have moved but nobody knows (capture never answered) or a hold could not be released.
    /// An Admin must check it with the provider; no new payment attempt and no void are started meanwhile (D-073, D-083).
    /// </summary>
    public bool NeedsAdmin { get; private set; }

    public string? GatewayAuthorizationReference { get; private set; }
    public string? GatewayCaptureReference { get; private set; }
    public string? GatewayVoidReference { get; private set; }

    /// <summary>The gateway's code for the last failed authorization, capture or void.</summary>
    public string? LastFailureCode { get; private set; }

    public DateTime? AuthorizedAtUtc { get; private set; }
    public DateTime? FundedAtUtc { get; private set; }
    public DateTime? VoidedAtUtc { get; private set; }

    private EscrowPayment() { } // EF Core

    /// <summary>Spec section 5 idempotency key, per authorization attempt (D-071).</summary>
    public string AuthorizationIdempotencyKey() => $"{Id}:authorize-{AuthorizationAttempt}";

    /// <summary>
    /// Spec section 5 idempotency key; one capture belongs to one authorization attempt (D-071). Every automatic retry
    /// of that capture uses this same key; only a new customer attempt changes it (D-073).
    /// </summary>
    public string CaptureIdempotencyKey() => $"{Id}:capture-{AuthorizationAttempt}";

    /// <summary>Spec section 5 idempotency key for releasing the hold of the current attempt (D-083).</summary>
    public string VoidIdempotencyKey() => $"{Id}:void-{AuthorizationAttempt}";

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
    /// Next AuthorizePaymentMethod. Resumes an attempt with an unknown outcome (same key), or starts a new attempt
    /// after a definite failure. Refused once the payment method is authorized, and while an Admin must check whether
    /// an earlier capture took the money (D-073).
    /// </summary>
    public ErrorOr<Success> BeginAuthorization(DateTime nowUtc)
    {
        if (NeedsAdmin)
        {
            return DomainErrors.EscrowPayment.PaymentUnderReview;
        }

        switch (Status)
        {
            case EscrowPaymentStatus.Authorizing:
                return Result.Success;

            case EscrowPaymentStatus.AuthorizationFailed:
            case EscrowPaymentStatus.FundingFailed:
                Status = EscrowPaymentStatus.Authorizing;
                AuthorizationAttempt++;
                GatewayAuthorizationReference = null;
                AuthorizedAtUtc = null;
                LastFailureCode = null;
                Touch(nowUtc);
                return Result.Success;

            case EscrowPaymentStatus.Voiding:
            case EscrowPaymentStatus.Voided:
            case EscrowPaymentStatus.VoidFailed:
                return DomainErrors.EscrowPayment.Closed;

            default:
                return DomainErrors.EscrowPayment.AlreadyAuthorized;
        }
    }

    /// <summary>2.1 -> PaymentMethodAuthorized. Does nothing if this attempt was already settled.</summary>
    public void RecordAuthorizationSucceeded(int attempt, string gatewayReference, DateTime nowUtc)
    {
        if (!IsInProgress(EscrowPaymentStatus.Authorizing, attempt))
        {
            return;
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
        if (!IsInProgress(EscrowPaymentStatus.Authorizing, attempt))
        {
            return;
        }

        Status = EscrowPaymentStatus.AuthorizationFailed;
        LastFailureCode = failureCode;
        AddDomainEvent(new PaymentAuthorizationFailed(Id, JobContractId, CustomerAccountId, attempt, failureCode)
        {
            OccurredOnUtc = nowUtc,
        });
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
        if (!IsInProgress(EscrowPaymentStatus.Capturing, attempt))
        {
            return;
        }

        Status = EscrowPaymentStatus.Funded;
        GatewayCaptureReference = gatewayReference;
        FundedAtUtc = nowUtc;
        LastFailureCode = null;
        AddDomainEvent(new EscrowFunded(Id, JobContractId, CustomerAccountId, Amount) { OccurredOnUtc = nowUtc });
    }

    /// <summary>2.2 -> EscrowFundingFailed. Does nothing if this capture was already settled.</summary>
    public void RecordCaptureDeclined(int attempt, string failureCode, DateTime nowUtc)
    {
        if (!IsInProgress(EscrowPaymentStatus.Capturing, attempt))
        {
            return;
        }

        Status = EscrowPaymentStatus.FundingFailed;
        LastFailureCode = failureCode;
        AddDomainEvent(new EscrowFundingFailed(Id, JobContractId, CustomerAccountId, attempt, failureCode)
        {
            OccurredOnUtc = nowUtc,
        });
    }

    /// <summary>
    /// 2.2 with no answer from the provider (D-073). Up to <paramref name="maxRetries"/> automatic retries, all with the
    /// same key. After that the capture is recorded as failed with an unknown outcome (EscrowFundingFailed), the Admin
    /// is alerted, and P10 can cancel the hire.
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

        Status = EscrowPaymentStatus.FundingFailed;
        NeedsAdmin = true;
        LastFailureCode = CaptureOutcomeUnknownCode;
        AddDomainEvent(new EscrowFundingFailed(
            Id, JobContractId, CustomerAccountId, attempt, CaptureOutcomeUnknownCode, OutcomeUnknown: true)
        {
            OccurredOnUtc = nowUtc,
        });
        return GatewayRetryDecision.GaveUp;
    }

    /// <summary>
    /// Start of VoidAuthorization after the hire was cancelled (D-083). Returns true when the gateway must be called.
    /// Only an authorization that was granted and never captured is voided. A capture with an unknown outcome is left
    /// to the Admin (voiding could hide a charge). An authorization with an unknown outcome has no reference to void,
    /// so it fails at once with AuthorizationVoidFailed and the Admin is alerted.
    /// </summary>
    public bool BeginVoid(DateTime nowUtc)
    {
        switch (Status)
        {
            case EscrowPaymentStatus.Voiding:
                return true;

            case EscrowPaymentStatus.Authorized:
            case EscrowPaymentStatus.FundingFailed when !NeedsAdmin:
                Status = EscrowPaymentStatus.Voiding;
                GatewayRetryCount = 0;
                Touch(nowUtc);
                return true;

            case EscrowPaymentStatus.Authorizing:
                FailVoid(AuthorizationOutcomeUnknownCode, outcomeUnknown: true, nowUtc);
                return false;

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

    private bool IsInProgress(EscrowPaymentStatus status, int attempt) =>
        Status == status && AuthorizationAttempt == attempt;
}

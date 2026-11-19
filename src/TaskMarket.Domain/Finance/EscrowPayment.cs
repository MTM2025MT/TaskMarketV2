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

    /// <summary>The gateway declined the capture; the customer can authorize again within the payment window (D-072).</summary>
    FundingFailed = 5,

    /// <summary>EscrowFunded: the money is held in escrow.</summary>
    Funded = 6,
}

/// <summary>
/// Escrow for one JobContract (spec section 6). Phase 3a covers rows 2.1 and 2.2; freeze, refund, release and split
/// come in later phases. Every gateway call is first recorded here (Authorizing / Capturing), so a call whose outcome
/// is unknown is repeated with the same idempotency key and can never be mistaken for "no money moved".
/// </summary>
public sealed class EscrowPayment : AggregateRoot<Guid>
{
    public Guid JobContractId { get; private set; }
    public Guid CustomerAccountId { get; private set; }

    /// <summary>The agreed contract price (spec section 15).</summary>
    public decimal Amount { get; private set; }

    public EscrowPaymentStatus Status { get; private set; }

    /// <summary>Starts at 1 and grows only when a new authorization follows a definite failure (D-071).</summary>
    public int AuthorizationAttempt { get; private set; }

    public string? GatewayAuthorizationReference { get; private set; }
    public string? GatewayCaptureReference { get; private set; }

    /// <summary>The gateway's code for the last declined authorization or capture.</summary>
    public string? LastFailureCode { get; private set; }

    public DateTime? AuthorizedAtUtc { get; private set; }
    public DateTime? FundedAtUtc { get; private set; }

    private EscrowPayment() { } // EF Core

    /// <summary>Spec section 5 idempotency key, per authorization attempt (D-071).</summary>
    public string AuthorizationIdempotencyKey() => $"{Id}:authorize-{AuthorizationAttempt}";

    /// <summary>Spec section 5 idempotency key; one capture belongs to one authorization attempt (D-071).</summary>
    public string CaptureIdempotencyKey() => $"{Id}:capture-{AuthorizationAttempt}";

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
    /// after a definite failure. Refused once the payment method is authorized.
    /// </summary>
    public ErrorOr<Success> BeginAuthorization(DateTime nowUtc)
    {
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
    /// outcome is unknown may be resumed (same key).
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

    private bool IsInProgress(EscrowPaymentStatus status, int attempt) =>
        Status == status && AuthorizationAttempt == attempt;
}

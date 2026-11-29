using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Finance;

/// <summary>2.1 AuthorizePaymentMethod succeeded (triggers P11).</summary>
public sealed record PaymentMethodAuthorized(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    decimal Amount,
    int AuthorizationAttempt) : DomainEvent;

/// <summary>
/// 2.1 AuthorizePaymentMethod failed; the customer can retry within the payment window. <paramref name="ConfirmedLater"/>
/// is true when the hourly job resolved an authorization that never answered (D-094): the customer is told to pay again,
/// and the hire is checked again in case the payment window is already over.
/// </summary>
public sealed record PaymentAuthorizationFailed(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    int AuthorizationAttempt,
    string FailureCode,
    bool ConfirmedLater = false) : DomainEvent;

/// <summary>2.2 CaptureEscrowFunds succeeded (triggers MarkContractFundedPolicy, D-079; P12 in Phase 4).</summary>
public sealed record EscrowFunded(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    decimal Amount) : DomainEvent;

/// <summary>
/// 2.2 CaptureEscrowFunds definitely failed: declined, or confirmed as failed after an unknown outcome (D-086). It can be
/// retried within the payment window (D-072).
/// </summary>
public sealed record EscrowFundingFailed(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    int AuthorizationAttempt,
    string FailureCode) : DomainEvent;

/// <summary>
/// D-086: the capture gave no answer within PaymentMaxRetries. The gateway is asked for the result in the background, and
/// the hire is cancelled at the confirmation deadline if it is still unknown then.
/// </summary>
public sealed record EscrowAwaitingConfirmation(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    int AuthorizationAttempt) : DomainEvent;

/// <summary>D-086: the capture was still unknown after PaymentConfirmationMaxDuration. An Admin must check it.</summary>
public sealed record EscrowConfirmationTimedOut(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    int AuthorizationAttempt) : DomainEvent;

/// <summary>2.8 RefundEscrowInFull: the whole amount went back to the customer (D-091).</summary>
public sealed record EscrowRefunded(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    decimal Amount) : DomainEvent;

/// <summary>D-091: the refund was declined or never answered. An Admin must return the money.</summary>
public sealed record EscrowRefundFailed(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    decimal Amount,
    string FailureCode,
    bool OutcomeUnknown) : DomainEvent;

/// <summary>
/// VoidAuthorization (D-083): an authorization hold was released, either for a cancelled hire or before the customer's
/// next attempt.
/// </summary>
public sealed record AuthorizationVoided(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    int AuthorizationAttempt) : DomainEvent;

/// <summary>
/// VoidAuthorization (D-083) could not release the hold: the provider declined, never answered, or the authorization
/// itself had an unknown outcome. An Admin must follow up.
/// </summary>
public sealed record AuthorizationVoidFailed(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    int AuthorizationAttempt,
    string FailureCode,
    bool OutcomeUnknown) : DomainEvent;

/// <summary>2.24 ReleaseEscrowFunds (triggers P20): the money now belongs to the contractor (D-098).</summary>
public sealed record EscrowReleased(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    decimal Amount) : DomainEvent;

/// <summary>2.7 RefundEscrowMinusCancellationFee (with EscrowPartiallyRefunded): the customer pays the cancellation fee (D-113).</summary>
public sealed record CancellationFeeCharged(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    decimal Fee) : DomainEvent;

/// <summary>
/// 2.7 RefundEscrowMinusCancellationFee (with CancellationFeeCharged; triggers P20, D-118): <paramref name="RefundedAmount"/>
/// went back to the customer and <paramref name="ContractorShare"/> is paid out to the contractor. They add up to the escrow.
/// </summary>
public sealed record EscrowPartiallyRefunded(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    decimal RefundedAmount,
    decimal ContractorShare) : DomainEvent;

/// <summary>2.20 FreezeEscrow (P18): a dispute is open; only the ruling may move the money (§9).</summary>
public sealed record EscrowFrozen(Guid EscrowPaymentId, Guid JobContractId, Guid CustomerAccountId, decimal Amount) : DomainEvent;

/// <summary>
/// 2.23 SplitEscrowFunds (triggers P20): <paramref name="CustomerPart"/> went back to the customer, <paramref name="ContractorPart"/>
/// is paid out to the contractor. They add up to the escrow (owner rule 5, D-122).
/// </summary>
public sealed record EscrowSplit(
    Guid EscrowPaymentId, Guid JobContractId, Guid CustomerAccountId, decimal CustomerPart, decimal ContractorPart) : DomainEvent;

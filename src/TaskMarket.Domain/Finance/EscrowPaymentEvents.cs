using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Finance;

/// <summary>2.1 AuthorizePaymentMethod succeeded (triggers P11).</summary>
public sealed record PaymentMethodAuthorized(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    decimal Amount,
    int AuthorizationAttempt) : DomainEvent;

/// <summary>2.1 AuthorizePaymentMethod was declined; the customer can retry within the payment window.</summary>
public sealed record PaymentAuthorizationFailed(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    int AuthorizationAttempt,
    string FailureCode) : DomainEvent;

/// <summary>2.2 CaptureEscrowFunds succeeded (triggers MarkContractFundedPolicy, D-079; P12 in Phase 4).</summary>
public sealed record EscrowFunded(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    decimal Amount) : DomainEvent;

/// <summary>
/// 2.2 CaptureEscrowFunds failed. A definite decline can be retried within the payment window (D-072).
/// <paramref name="OutcomeUnknown"/> is true when the provider never answered within PaymentMaxRetries: the money may
/// have moved, so an Admin must check it and the customer cannot start a new attempt (D-073).
/// </summary>
public sealed record EscrowFundingFailed(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    int AuthorizationAttempt,
    string FailureCode,
    bool OutcomeUnknown = false) : DomainEvent;

/// <summary>VoidAuthorization (D-083): the authorization hold of a cancelled hire was released.</summary>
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

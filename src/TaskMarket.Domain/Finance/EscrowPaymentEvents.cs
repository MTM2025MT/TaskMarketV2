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

/// <summary>2.2 CaptureEscrowFunds succeeded (triggers P12 in Phase 4).</summary>
public sealed record EscrowFunded(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    decimal Amount) : DomainEvent;

/// <summary>2.2 CaptureEscrowFunds was declined; it can be retried within the payment window (D-072).</summary>
public sealed record EscrowFundingFailed(
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid CustomerAccountId,
    int AuthorizationAttempt,
    string FailureCode) : DomainEvent;

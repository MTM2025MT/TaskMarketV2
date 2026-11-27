namespace TaskMarket.Application.Common.Abstractions;

public enum PaymentGatewayOutcome
{
    Succeeded = 1,

    /// <summary>The provider gave a definite "no": no money moved for this key.</summary>
    Declined = 2,

    /// <summary>No definite answer (timeout, outage). Money may or may not have moved: repeat with the same key.</summary>
    Unavailable = 3,
}

/// <summary>Reference and failure code are at most 200 characters.</summary>
public sealed record PaymentGatewayResult(PaymentGatewayOutcome Outcome, string? Reference, string? FailureCode)
{
    public static readonly PaymentGatewayResult Unavailable = new(PaymentGatewayOutcome.Unavailable, null, null);

    public static PaymentGatewayResult Succeeded(string reference) => new(PaymentGatewayOutcome.Succeeded, reference, null);

    public static PaymentGatewayResult Declined(string failureCode) => new(PaymentGatewayOutcome.Declined, null, failureCode);
}

/// <param name="IdempotencyKey">{EscrowPaymentId}:{operation} (spec section 5, D-071).</param>
/// <param name="Amount">The amount to hold.</param>
/// <param name="PaymentMethodToken">Opaque token from the provider's client side. Never stored or logged (D-078).</param>
public sealed record AuthorizePaymentRequest(string IdempotencyKey, decimal Amount, string PaymentMethodToken);

/// <param name="IdempotencyKey">{EscrowPaymentId}:{operation} (spec section 5, D-071).</param>
/// <param name="Amount">The amount to capture.</param>
/// <param name="AuthorizationReference">The provider's reference of the authorization.</param>
public sealed record CapturePaymentRequest(string IdempotencyKey, decimal Amount, string AuthorizationReference);

/// <param name="IdempotencyKey">{EscrowPaymentId}:{operation} (spec section 5, D-071).</param>
/// <param name="AuthorizationReference">The provider's reference of the authorization to release.</param>
public sealed record VoidAuthorizationRequest(string IdempotencyKey, string AuthorizationReference);

/// <param name="IdempotencyKey">{EscrowPaymentId}:{operation} (spec section 5, D-071).</param>
/// <param name="Amount">The amount to return to the customer.</param>
/// <param name="CaptureReference">The provider's reference of the capture to refund.</param>
public sealed record RefundPaymentRequest(string IdempotencyKey, decimal Amount, string CaptureReference);

/// <param name="IdempotencyKey">{EscrowPaymentId}:payout-{attempt} (spec section 5, D-099).</param>
/// <param name="Amount">The net amount the contractor receives (released amount minus the platform fee, D-100).</param>
/// <param name="ContractorProfileId">Who is paid. A real provider needs the contractor's payout account (Phase 5, D-101).</param>
public sealed record PayoutRequest(string IdempotencyKey, decimal Amount, Guid ContractorProfileId);

public enum PaymentOperationStatus
{
    /// <summary>The operation with this key was carried out (money held, taken, released or returned).</summary>
    Succeeded = 1,

    /// <summary>The operation with this key definitely did not happen (declined, or the provider has no such operation).</summary>
    Failed = 2,

    /// <summary>The provider could not tell (down, timeout). Ask again later.</summary>
    Unknown = 3,
}

/// <summary>Answer of <see cref="IPaymentGateway.GetOperationStatusAsync"/>. Reference and failure code are at most 200 characters.</summary>
public sealed record PaymentOperationStatusResult(PaymentOperationStatus Status, string? Reference, string? FailureCode)
{
    public static readonly PaymentOperationStatusResult Unknown = new(PaymentOperationStatus.Unknown, null, null);

    public static PaymentOperationStatusResult Succeeded(string reference) => new(PaymentOperationStatus.Succeeded, reference, null);

    public static PaymentOperationStatusResult Failed(string failureCode) => new(PaymentOperationStatus.Failed, null, failureCode);
}

/// <summary>
/// Payment provider (spec sections 3 and 12). Only a fake exists for now. Phase 3a has the operations it uses;
/// refund, split and payout are added with their rows. The same key must always give the same result.
/// </summary>
public interface IPaymentGateway
{
    Task<PaymentGatewayResult> AuthorizeAsync(AuthorizePaymentRequest request, CancellationToken cancellationToken);

    Task<PaymentGatewayResult> CaptureAsync(CapturePaymentRequest request, CancellationToken cancellationToken);

    /// <summary>Releases an authorization that will never be captured (D-083). Not in spec section 12 (owner request).</summary>
    Task<PaymentGatewayResult> VoidAuthorizationAsync(VoidAuthorizationRequest request, CancellationToken cancellationToken);

    /// <summary>Returns a captured amount to the customer: row 2.8 RefundEscrowInFull (spec section 12), used early by D-091.</summary>
    Task<PaymentGatewayResult> RefundAsync(RefundPaymentRequest request, CancellationToken cancellationToken);

    /// <summary>Pays the contractor the net amount of a released escrow: row 2.25 PayoutContractor (spec section 12, D-101).</summary>
    Task<PaymentGatewayResult> PayoutAsync(PayoutRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Asks the provider what happened to the operation with this idempotency key, without repeating it (D-086, owner
    /// request; not in spec section 12). Used when a call never answered.
    /// </summary>
    Task<PaymentOperationStatusResult> GetOperationStatusAsync(string idempotencyKey, CancellationToken cancellationToken);
}

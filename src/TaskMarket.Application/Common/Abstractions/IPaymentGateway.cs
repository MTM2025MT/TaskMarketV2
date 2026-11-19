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
}

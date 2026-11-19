using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;

namespace TaskMarket.Infrastructure.Payments;

public enum FakePaymentOutcome
{
    Succeed = 1,
    Decline = 2,
    Unavailable = 3,

    /// <summary>
    /// The operation is carried out but the answer is lost, as with a timeout after the provider charged (D-090).
    /// The caller sees "Unavailable"; a retry with the same key gets the stored success and nothing is applied twice.
    /// </summary>
    SucceedButResponseLost = 4,
}

/// <summary>Configuration section "Payments:Fake". Changes in appsettings apply without a restart.</summary>
public sealed class FakePaymentGatewayOptions
{
    public const string SectionName = "Payments:Fake";

    public FakePaymentOutcome AuthorizeOutcome { get; init; } = FakePaymentOutcome.Succeed;
    public FakePaymentOutcome CaptureOutcome { get; init; } = FakePaymentOutcome.Succeed;

    /// <summary>The fake moves no real money, so a Production host refuses to start unless this is set (D-082).</summary>
    public bool AllowInProduction { get; init; }

    public bool IsValid() => Enum.IsDefined(AuthorizeOutcome) && Enum.IsDefined(CaptureOutcome);

    public void EnsureAllowedIn(string environmentName)
    {
        if (string.Equals(environmentName, Environments.Production, StringComparison.OrdinalIgnoreCase) && !AllowInProduction)
        {
            throw new InvalidOperationException(
                "FakePaymentGateway moves no real money and is refused in Production. "
                + "Set Payments:Fake:AllowInProduction to true only for a demo deployment.");
        }
    }
}

/// <summary>One call received by the fake.</summary>
public sealed record FakePaymentCall(string Operation, string IdempotencyKey, decimal Amount);

/// <summary>
/// IPaymentGateway without a provider (spec section 3). Authorize and capture return their configured outcome; void is a
/// no-op success (D-083). Like a real provider, a key that already has a definite result returns that result again and
/// is never applied twice; "Unavailable" is not remembered. Results live in memory only.
/// </summary>
public sealed class FakePaymentGateway(IOptionsMonitor<FakePaymentGatewayOptions> options) : IPaymentGateway
{
    public const string AuthorizeOperation = "authorize";
    public const string CaptureOperation = "capture";
    public const string VoidOperation = "void";
    public const string DeclinedCode = "fake_declined";

    private readonly ConcurrentDictionary<string, PaymentGatewayResult> _results = new();
    private readonly ConcurrentQueue<FakePaymentCall> _calls = new();
    private readonly ConcurrentQueue<FakePaymentCall> _applied = new();

    /// <summary>Every call received, including repeats of the same key.</summary>
    public IReadOnlyList<FakePaymentCall> Calls => _calls.ToList();

    /// <summary>Operations actually carried out (money held, taken or released): at most once per key.</summary>
    public IReadOnlyList<FakePaymentCall> Applied => _applied.ToList();

    public Task<PaymentGatewayResult> AuthorizeAsync(AuthorizePaymentRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Execute(AuthorizeOperation, request.IdempotencyKey, request.Amount, options.CurrentValue.AuthorizeOutcome));

    public Task<PaymentGatewayResult> CaptureAsync(CapturePaymentRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Execute(CaptureOperation, request.IdempotencyKey, request.Amount, options.CurrentValue.CaptureOutcome));

    public Task<PaymentGatewayResult> VoidAuthorizationAsync(VoidAuthorizationRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Execute(VoidOperation, request.IdempotencyKey, 0m, FakePaymentOutcome.Succeed));

    private PaymentGatewayResult Execute(string operation, string key, decimal amount, FakePaymentOutcome outcome)
    {
        var call = new FakePaymentCall(operation, key, amount);
        _calls.Enqueue(call);

        if (_results.TryGetValue(key, out var existing))
        {
            return existing;
        }

        switch (outcome)
        {
            case FakePaymentOutcome.Succeed:
            case FakePaymentOutcome.SucceedButResponseLost:
                var success = PaymentGatewayResult.Succeeded($"fake_{operation}_{Guid.NewGuid():N}");
                if (_results.TryAdd(key, success))
                {
                    _applied.Enqueue(call);
                }
                else
                {
                    success = _results[key];
                }

                return outcome == FakePaymentOutcome.Succeed ? success : PaymentGatewayResult.Unavailable;

            case FakePaymentOutcome.Decline:
                return _results.GetOrAdd(key, PaymentGatewayResult.Declined(DeclinedCode));

            default:
                return PaymentGatewayResult.Unavailable;
        }
    }
}

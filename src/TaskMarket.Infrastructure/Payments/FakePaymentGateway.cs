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
/// IPaymentGateway without a provider (spec section 3). Each operation returns its configured outcome. Like a real
/// provider, a key that already has a definite result returns that result again; "Unavailable" is not remembered.
/// Results live in memory only.
/// </summary>
public sealed class FakePaymentGateway(IOptionsMonitor<FakePaymentGatewayOptions> options) : IPaymentGateway
{
    public const string AuthorizeOperation = "authorize";
    public const string CaptureOperation = "capture";
    public const string DeclinedCode = "fake_declined";

    private readonly ConcurrentDictionary<string, PaymentGatewayResult> _results = new();
    private readonly ConcurrentQueue<FakePaymentCall> _calls = new();

    public IReadOnlyList<FakePaymentCall> Calls => _calls.ToList();

    public Task<PaymentGatewayResult> AuthorizeAsync(AuthorizePaymentRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Execute(AuthorizeOperation, request.IdempotencyKey, request.Amount, options.CurrentValue.AuthorizeOutcome));

    public Task<PaymentGatewayResult> CaptureAsync(CapturePaymentRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Execute(CaptureOperation, request.IdempotencyKey, request.Amount, options.CurrentValue.CaptureOutcome));

    private PaymentGatewayResult Execute(string operation, string key, decimal amount, FakePaymentOutcome outcome)
    {
        _calls.Enqueue(new FakePaymentCall(operation, key, amount));

        if (_results.TryGetValue(key, out var existing))
        {
            return existing;
        }

        return outcome switch
        {
            FakePaymentOutcome.Succeed => _results.GetOrAdd(key, PaymentGatewayResult.Succeeded($"fake_{operation}_{Guid.NewGuid():N}")),
            FakePaymentOutcome.Decline => _results.GetOrAdd(key, PaymentGatewayResult.Declined(DeclinedCode)),
            _ => PaymentGatewayResult.Unavailable,
        };
    }
}

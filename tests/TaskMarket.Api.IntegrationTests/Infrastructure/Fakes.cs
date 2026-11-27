using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Infrastructure.Payments;

namespace TaskMarket.Api.IntegrationTests.Infrastructure;

/// <summary>Real time plus an adjustable offset, so tests can move past deadlines.</summary>
public sealed class FakeClock : IClock
{
    public TimeSpan Offset { get; set; }

    public DateTime UtcNow => DateTime.UtcNow + Offset;

    public void Advance(TimeSpan by) => Offset += by;

    public void Reset() => Offset = TimeSpan.Zero;
}

/// <summary>Captures emails instead of sending them.</summary>
public sealed partial class FakeEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    public IReadOnlyList<EmailMessage> Sent => _sent.ToList();

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        _sent.Enqueue(message);
        return Task.CompletedTask;
    }

    public IReadOnlyList<EmailMessage> SentTo(string email) =>
        _sent.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Extracts accountId and token from the last verification email sent to <paramref name="email"/>.</summary>
    public (Guid AccountId, string Token) LastVerificationLink(string email)
    {
        var message = SentTo(email).LastOrDefault()
            ?? throw new InvalidOperationException($"No email was sent to {email}.");
        var match = LinkRegex().Match(message.TextBody);
        if (!match.Success)
        {
            throw new InvalidOperationException("No verification link in email: " + message.TextBody);
        }

        return (Guid.Parse(match.Groups["id"].Value), match.Groups["token"].Value);
    }

    [GeneratedRegex(@"accountId=(?<id>[0-9a-fA-F-]{36})&token=(?<token>[A-Za-z0-9_\-]+)")]
    private static partial Regex LinkRegex();
}

/// <summary>Options a test can change while the host runs, like a reloaded configuration file.</summary>
public sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue { get; set; } = value;

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

/// <summary>
/// The real FakePaymentGateway, except that a test can make VoidAuthorization decline or go unanswered. The production
/// fake always voids successfully (D-083), so the failure paths need this override.
/// </summary>
public sealed class TestPaymentGateway(FakePaymentGateway inner) : IPaymentGateway
{
    public const string VoidDeclinedCode = "test_void_declined";

    /// <summary>Null: use the fake's success.</summary>
    public FakePaymentOutcome? VoidOutcome { get; set; }

    public ConcurrentQueue<string> OverriddenVoidKeys { get; } = new();

    public Task<PaymentGatewayResult> AuthorizeAsync(AuthorizePaymentRequest request, CancellationToken cancellationToken) =>
        inner.AuthorizeAsync(request, cancellationToken);

    public Task<PaymentGatewayResult> CaptureAsync(CapturePaymentRequest request, CancellationToken cancellationToken) =>
        inner.CaptureAsync(request, cancellationToken);

    public Task<PaymentGatewayResult> RefundAsync(RefundPaymentRequest request, CancellationToken cancellationToken) =>
        inner.RefundAsync(request, cancellationToken);

    /// <summary>
    /// Answers for the next payout calls, used before the fake: lets a test decline one attempt and let the next succeed
    /// inside one outbox run. Each overridden call is recorded in <see cref="OverriddenPayoutKeys"/>.
    /// </summary>
    public ConcurrentQueue<PaymentGatewayResult> NextPayoutResults { get; } = new();

    public ConcurrentQueue<string> OverriddenPayoutKeys { get; } = new();

    public Task<PaymentGatewayResult> PayoutAsync(PayoutRequest request, CancellationToken cancellationToken)
    {
        if (!NextPayoutResults.TryDequeue(out var result))
        {
            return inner.PayoutAsync(request, cancellationToken);
        }

        OverriddenPayoutKeys.Enqueue(request.IdempotencyKey);
        return Task.FromResult(result);
    }

    public Task<PaymentOperationStatusResult> GetOperationStatusAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        inner.GetOperationStatusAsync(idempotencyKey, cancellationToken);

    public Task<PaymentGatewayResult> VoidAuthorizationAsync(VoidAuthorizationRequest request, CancellationToken cancellationToken)
    {
        if (VoidOutcome is null)
        {
            return inner.VoidAuthorizationAsync(request, cancellationToken);
        }

        OverriddenVoidKeys.Enqueue(request.IdempotencyKey);
        return Task.FromResult(VoidOutcome == FakePaymentOutcome.Decline
            ? PaymentGatewayResult.Declined(VoidDeclinedCode)
            : PaymentGatewayResult.Unavailable);
    }
}

/// <summary>Records scheduled System commands (no Hangfire in tests).</summary>
public sealed class FakeJobScheduler : IJobScheduler
{
    public ConcurrentQueue<(object Command, DateTime RunAtUtc)> Scheduled { get; } = new();

    public string Schedule<TCommand>(TCommand command, DateTime runAtUtc)
        where TCommand : IBaseCommand
    {
        Scheduled.Enqueue((command, runAtUtc));
        return Guid.NewGuid().ToString();
    }

    public void Cancel(string jobId)
    {
    }
}

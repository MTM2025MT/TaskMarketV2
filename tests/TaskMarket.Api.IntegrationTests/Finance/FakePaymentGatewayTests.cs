using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Infrastructure.Payments;

namespace TaskMarket.Api.IntegrationTests.Finance;

/// <summary>FakePaymentGateway: configurable outcomes and idempotency keys (spec sections 3 and 5).</summary>
public class FakePaymentGatewayTests
{
    private readonly TestOptionsMonitor<FakePaymentGatewayOptions> _options = new(new FakePaymentGatewayOptions());

    private FakePaymentGateway Gateway() => new(_options);

    private static AuthorizePaymentRequest Authorize(string key) => new(key, 100m, "token");

    private static CapturePaymentRequest Capture(string key) => new(key, 100m, "auth-reference");

    [Fact]
    public async Task By_default_both_operations_succeed()
    {
        var gateway = Gateway();

        var authorized = await gateway.AuthorizeAsync(Authorize("p:authorize-1"), CancellationToken.None);
        var captured = await gateway.CaptureAsync(Capture("p:capture-1"), CancellationToken.None);

        authorized.Outcome.ShouldBe(PaymentGatewayOutcome.Succeeded);
        authorized.Reference.ShouldNotBeNullOrEmpty();
        captured.Outcome.ShouldBe(PaymentGatewayOutcome.Succeeded);
        gateway.Calls.ShouldBe(
        [
            new FakePaymentCall(FakePaymentGateway.AuthorizeOperation, "p:authorize-1", 100m),
            new FakePaymentCall(FakePaymentGateway.CaptureOperation, "p:capture-1", 100m),
        ]);
    }

    [Fact]
    public async Task Each_operation_has_its_own_configured_outcome()
    {
        _options.CurrentValue = new FakePaymentGatewayOptions
        {
            AuthorizeOutcome = FakePaymentOutcome.Decline,
            CaptureOutcome = FakePaymentOutcome.Unavailable,
        };
        var gateway = Gateway();

        var authorized = await gateway.AuthorizeAsync(Authorize("p:authorize-1"), CancellationToken.None);
        var captured = await gateway.CaptureAsync(Capture("p:capture-1"), CancellationToken.None);

        authorized.Outcome.ShouldBe(PaymentGatewayOutcome.Declined);
        authorized.FailureCode.ShouldBe(FakePaymentGateway.DeclinedCode);
        captured.ShouldBe(PaymentGatewayResult.Unavailable);
    }

    [Fact]
    public async Task The_same_key_returns_the_first_definite_result()
    {
        var gateway = Gateway();
        var first = await gateway.CaptureAsync(Capture("p:capture-1"), CancellationToken.None);

        _options.CurrentValue = new FakePaymentGatewayOptions { CaptureOutcome = FakePaymentOutcome.Decline };
        var second = await gateway.CaptureAsync(Capture("p:capture-1"), CancellationToken.None);

        second.ShouldBe(first);
    }

    [Fact]
    public async Task Unavailable_is_not_remembered_so_the_same_key_can_succeed_later()
    {
        _options.CurrentValue = new FakePaymentGatewayOptions { CaptureOutcome = FakePaymentOutcome.Unavailable };
        var gateway = Gateway();
        await gateway.CaptureAsync(Capture("p:capture-1"), CancellationToken.None);

        _options.CurrentValue = new FakePaymentGatewayOptions();
        var retried = await gateway.CaptureAsync(Capture("p:capture-1"), CancellationToken.None);

        retried.Outcome.ShouldBe(PaymentGatewayOutcome.Succeeded);
    }

    // D-090: the provider charged, but the answer was lost on the way back.
    [Fact]
    public async Task A_lost_response_is_applied_once_and_the_retry_with_the_same_key_gets_the_success()
    {
        _options.CurrentValue = new FakePaymentGatewayOptions { CaptureOutcome = FakePaymentOutcome.SucceedButResponseLost };
        var gateway = Gateway();

        var lost = await gateway.CaptureAsync(Capture("p:capture-1"), CancellationToken.None);
        var retried = await gateway.CaptureAsync(Capture("p:capture-1"), CancellationToken.None);
        var newKey = await gateway.CaptureAsync(Capture("p:capture-2"), CancellationToken.None);

        lost.ShouldBe(PaymentGatewayResult.Unavailable);
        retried.Outcome.ShouldBe(PaymentGatewayOutcome.Succeeded);
        newKey.ShouldBe(PaymentGatewayResult.Unavailable);
        gateway.Calls.Count.ShouldBe(3);
        gateway.Applied.Select(c => c.IdempotencyKey).ShouldBe(["p:capture-1", "p:capture-2"]); // a new key charges again
    }

    // D-083: void is a no-op success in the fake, remembered per key.
    [Fact]
    public async Task Void_always_succeeds_once_per_key()
    {
        _options.CurrentValue = new FakePaymentGatewayOptions
        {
            AuthorizeOutcome = FakePaymentOutcome.Decline,
            CaptureOutcome = FakePaymentOutcome.Unavailable,
        };
        var gateway = Gateway();

        var first = await gateway.VoidAuthorizationAsync(new VoidAuthorizationRequest("p:void-1", "auth-reference"), CancellationToken.None);
        var again = await gateway.VoidAuthorizationAsync(new VoidAuthorizationRequest("p:void-1", "auth-reference"), CancellationToken.None);

        first.Outcome.ShouldBe(PaymentGatewayOutcome.Succeeded);
        again.ShouldBe(first);
        gateway.Applied.ShouldHaveSingleItem().ShouldBe(new FakePaymentCall(FakePaymentGateway.VoidOperation, "p:void-1", 0m));
    }

    // D-082
    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void The_fake_is_allowed_outside_Production(string environment)
    {
        Should.NotThrow(() => new FakePaymentGatewayOptions().EnsureAllowedIn(environment));
    }

    [Fact]
    public void The_fake_is_refused_in_Production_unless_explicitly_allowed()
    {
        Should.Throw<InvalidOperationException>(() => new FakePaymentGatewayOptions().EnsureAllowedIn("Production"));
        Should.NotThrow(() => new FakePaymentGatewayOptions { AllowInProduction = true }.EnsureAllowedIn("Production"));
    }
}

using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Domain.Tests.Finance;

/// <summary>Row 2.25 and the Payout rules of spec section 9 (D-099, D-100).</summary>
public class PayoutTests
{
    private const int MaxRetries = 3;
    private static readonly DateTime Now = new(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid EscrowId = Guid.NewGuid();

    private static Payout NewPayout(decimal gross = 100m, decimal feePercent = 10m) =>
        Payout.Create(EscrowId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), gross, feePercent, Now).Value;

    // G: fee rounding; fee + net = gross.
    [Theory]
    [InlineData(100.00, 10, 10.00, 90.00)]
    [InlineData(0.05, 10, 0.01, 0.04)]
    [InlineData(33.33, 10, 3.33, 30.00)]
    [InlineData(0.15, 10, 0.02, 0.13)]
    [InlineData(99.99, 12.5, 12.50, 87.49)]
    [InlineData(50.00, 0, 0.00, 50.00)]
    [InlineData(50.00, 100, 50.00, 0.00)]
    public void Given_gross_and_percent_When_created_Then_fee_is_rounded_and_fee_plus_net_equals_gross(
        decimal gross, decimal percent, decimal fee, decimal net)
    {
        var payout = NewPayout(gross, percent);

        payout.PlatformFee.ShouldBe(fee);
        payout.NetAmount.ShouldBe(net);
        (payout.PlatformFee + payout.NetAmount).ShouldBe(gross);
        payout.PlatformFeePercent.ShouldBe(percent);
    }

    [Fact]
    public void Given_new_payout_Then_first_attempt_is_in_progress_with_its_key_and_no_event()
    {
        var payout = NewPayout();

        payout.Status.ShouldBe(PayoutStatus.Paying);
        payout.Attempt.ShouldBe(1);
        payout.IdempotencyKey().ShouldBe($"{EscrowId}:payout-1");
        payout.DomainEvents.ShouldBeEmpty();
        payout.BeginAttempt(1, Now).ShouldBeTrue();
    }

    [Fact]
    public void Given_invalid_input_When_created_Then_error()
    {
        Payout.Create(EscrowId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 0m, 10m, Now).FirstError
            .ShouldBe(DomainErrors.Payout.AmountMustBePositive);
        Payout.Create(EscrowId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 10m, 101m, Now).FirstError
            .ShouldBe(DomainErrors.Payout.InvalidFeePercent);
    }

    // 2.25 -> PlatformFeeDeducted + ContractorPaidOut (both)
    [Fact]
    public void Given_paying_When_gateway_succeeds_Then_PlatformFeeDeducted_and_ContractorPaidOut()
    {
        var payout = NewPayout();

        payout.RecordSucceeded(1, "payout-ref", Now);

        payout.DomainEvents.Count.ShouldBe(2);
        payout.DomainEvents.OfType<PlatformFeeDeducted>().ShouldHaveSingleItem().PlatformFee.ShouldBe(10m);
        payout.DomainEvents.OfType<ContractorPaidOut>().ShouldHaveSingleItem().NetAmount.ShouldBe(90m);
        payout.Status.ShouldBe(PayoutStatus.PaidOut);
        payout.PaidOutAtUtc.ShouldBe(Now);

        payout.RecordSucceeded(1, "again", Now); // settled: nothing more
        payout.DomainEvents.Count.ShouldBe(2);
        payout.BeginAttempt(1, Now).ShouldBeFalse();
        payout.BeginAttempt(2, Now).ShouldBeFalse();
    }

    // E: no answer -> retry with the same key (attempt unchanged).
    [Fact]
    public void Given_no_answer_When_retries_remain_Then_retry_with_the_same_key()
    {
        var payout = NewPayout();

        payout.RecordOutcomeUnknown(1, MaxRetries, Now).ShouldBe(GatewayRetryDecision.Retry);

        payout.Status.ShouldBe(PayoutStatus.Paying);
        payout.RetryCount.ShouldBe(1);
        payout.IdempotencyKey().ShouldBe($"{EscrowId}:payout-1");
        payout.DomainEvents.ShouldBeEmpty();
        payout.BeginAttempt(1, Now).ShouldBeTrue();
    }

    // F: after PayoutMaxRetries without an answer -> Failed, NeedsAdmin, never a new key.
    [Fact]
    public void Given_no_answer_after_max_retries_Then_Failed_NeedsAdmin_and_final_event()
    {
        var payout = NewPayout();
        for (var i = 0; i < MaxRetries; i++)
        {
            payout.RecordOutcomeUnknown(1, MaxRetries, Now).ShouldBe(GatewayRetryDecision.Retry);
        }

        payout.RecordOutcomeUnknown(1, MaxRetries, Now).ShouldBe(GatewayRetryDecision.GaveUp);

        var evt = payout.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorPayoutFailed>();
        evt.Final.ShouldBeTrue();
        evt.OutcomeUnknown.ShouldBeTrue();
        payout.Status.ShouldBe(PayoutStatus.Failed);
        payout.NeedsAdmin.ShouldBeTrue();
        payout.Attempt.ShouldBe(1);
        payout.BeginAttempt(2, Now).ShouldBeFalse();
        payout.RecordOutcomeUnknown(1, MaxRetries, Now).ShouldBe(GatewayRetryDecision.NotInProgress);
    }

    // F: a definite refusal -> ContractorPayoutFailed (not final); the next attempt gets a new key.
    [Fact]
    public void Given_refusal_When_retries_remain_Then_ContractorPayoutFailed_and_next_attempt_has_a_new_key()
    {
        var payout = NewPayout();

        payout.RecordDeclined(1, "account_closed", MaxRetries, Now);

        var evt = payout.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorPayoutFailed>();
        evt.Attempt.ShouldBe(1);
        evt.Final.ShouldBeFalse();
        evt.FailureCode.ShouldBe("account_closed");
        payout.Status.ShouldBe(PayoutStatus.Declined);
        payout.NeedsAdmin.ShouldBeFalse();

        payout.BeginAttempt(1, Now).ShouldBeFalse(); // the refused attempt is never repeated
        payout.BeginAttempt(3, Now).ShouldBeFalse(); // only the next one
        payout.BeginAttempt(2, Now).ShouldBeTrue();
        payout.IdempotencyKey().ShouldBe($"{EscrowId}:payout-2");
        payout.RetryCount.ShouldBe(1);
        payout.BeginAttempt(2, Now).ShouldBeTrue(); // resuming the same attempt is allowed and not counted again
        payout.RetryCount.ShouldBe(1);
    }

    // F: refusals and no-answers share one counter: at most 1 + PayoutMaxRetries calls.
    [Fact]
    public void Given_mixed_failures_Then_the_payout_fails_after_max_retries_in_total()
    {
        var payout = NewPayout();
        payout.RecordOutcomeUnknown(1, MaxRetries, Now).ShouldBe(GatewayRetryDecision.Retry); // call 2
        payout.RecordDeclined(1, "declined", MaxRetries, Now);
        payout.BeginAttempt(2, Now).ShouldBeTrue(); // call 3
        payout.RecordDeclined(2, "declined", MaxRetries, Now);
        payout.BeginAttempt(3, Now).ShouldBeTrue(); // call 4
        payout.RetryCount.ShouldBe(MaxRetries);
        payout.ClearDomainEvents();

        payout.RecordDeclined(3, "declined", MaxRetries, Now);

        var evt = payout.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorPayoutFailed>();
        evt.Final.ShouldBeTrue();
        evt.OutcomeUnknown.ShouldBeFalse();
        payout.Status.ShouldBe(PayoutStatus.Failed);
        payout.NeedsAdmin.ShouldBeTrue();
        payout.BeginAttempt(4, Now).ShouldBeFalse();
    }

    [Fact]
    public void Given_settled_attempt_When_an_old_result_arrives_Then_nothing_happens()
    {
        var payout = NewPayout();
        payout.RecordDeclined(1, "declined", MaxRetries, Now);
        payout.BeginAttempt(2, Now);
        payout.ClearDomainEvents();

        payout.RecordSucceeded(1, "late", Now);
        payout.RecordDeclined(1, "late", MaxRetries, Now);

        payout.DomainEvents.ShouldBeEmpty();
        payout.Status.ShouldBe(PayoutStatus.Paying);
        payout.Attempt.ShouldBe(2);
    }
}

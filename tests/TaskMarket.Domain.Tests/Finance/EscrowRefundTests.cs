using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Domain.Tests.Finance;

/// <summary>Rows 2.7 and 2.8 for funded escrows (D-113, D-118) and "money must add up" (item E).</summary>
public class EscrowRefundTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Scheduled = Now.AddDays(3);
    private static readonly TimeSpan FreeBefore = TimeSpan.FromHours(24);
    private static readonly Guid ContractId = Guid.NewGuid();

    private static EscrowPayment Funded(decimal amount = 200m)
    {
        var payment = EscrowPayment.Open(ContractId, Guid.NewGuid(), amount, Now).Value;
        payment.RecordAuthorizationSucceeded(1, "auth-1", Now);
        payment.BeginCapture(1, Now);
        payment.RecordCaptureSucceeded(1, "capture-1", Now);
        payment.ClearDomainEvents();
        return payment;
    }

    // ---- 2.8 RefundEscrowInFull

    [Fact]
    public void Given_funded_When_BeginFullRefund_Then_Refunding_everything_and_on_success_EscrowRefunded()
    {
        var payment = Funded();

        payment.BeginFullRefund(ContractId, Now).Value.ShouldBeTrue();

        payment.Status.ShouldBe(EscrowPaymentStatus.Refunding);
        payment.RefundKind.ShouldBe(RefundKind.Full);
        payment.RefundAmountDue.ShouldBe(200m);
        payment.ContractorShareAmount.ShouldBe(0m);
        payment.DomainEvents.ShouldBeEmpty();

        payment.RecordRefundSucceeded("refund-ref", Now);
        payment.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        payment.ContractorPayoutAmount.ShouldBeNull();
        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowRefunded>().Amount.ShouldBe(200m);
    }

    // G: a repeated command resumes a refund in progress (same key) and does nothing once it is done.
    [Fact]
    public void Given_refund_in_progress_or_done_When_begun_again_Then_resume_or_nothing()
    {
        var payment = Funded();
        payment.BeginFullRefund(ContractId, Now).Value.ShouldBeTrue();
        var key = payment.RefundIdempotencyKey();

        payment.BeginFullRefund(ContractId, Now).Value.ShouldBeTrue();
        payment.RefundIdempotencyKey().ShouldBe(key);
        payment.BeginRefundMinusCancellationFee(ContractId, Now, Scheduled, FreeBefore, 10m, Now).Value.ShouldBeTrue();
        payment.RefundKind.ShouldBe(RefundKind.Full); // the refund that started first decides

        payment.RecordRefundSucceeded("refund-ref", Now);
        payment.ClearDomainEvents();
        payment.BeginFullRefund(ContractId, Now).Value.ShouldBeFalse();
        payment.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_escrow_not_funded_or_of_another_contract_When_refund_begins_Then_refused()
    {
        var authorized = EscrowPayment.Open(ContractId, Guid.NewGuid(), 200m, Now).Value;
        authorized.RecordAuthorizationSucceeded(1, "auth-1", Now);
        authorized.BeginFullRefund(ContractId, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotFunded);

        var released = Funded();
        released.Release(ContractId, 200m, Now).IsError.ShouldBeFalse();
        released.BeginFullRefund(ContractId, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotFunded);

        Funded().BeginFullRefund(Guid.NewGuid(), Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.OfAnotherContract);
    }

    // ---- 2.7 RefundEscrowMinusCancellationFee

    // E: the fee depends on the cancel time; exactly CancellationFreeBefore before the date is free; fee + refund = amount.
    [Theory]
    [InlineData(200.00, 48, 10, 0.00)] // two days before: free
    [InlineData(200.00, 24, 10, 0.00)] // exactly 24 h before: free
    [InlineData(200.00, 23.99, 10, 20.00)] // just after the free period
    [InlineData(200.00, 1, 10, 20.00)]
    [InlineData(33.33, 2, 10, 3.33)]
    [InlineData(0.05, 2, 10, 0.01)] // half a cent rounds away from zero (D-100)
    [InlineData(99.99, 2, 12.5, 12.50)]
    [InlineData(50.00, 2, 100, 50.00)]
    public void Given_cancel_time_When_fee_is_computed_Then_free_before_the_limit_and_rounded_to_cents(
        decimal amount, double hoursBefore, decimal percent, decimal fee)
    {
        var cancelledAt = Scheduled - TimeSpan.FromHours(hoursBefore);

        EscrowPayment.CancellationFee(amount, cancelledAt, Scheduled, FreeBefore, percent).ShouldBe(fee);
    }

    [Fact]
    public void Given_late_cancel_When_refund_minus_fee_succeeds_Then_both_events_and_parts_add_up()
    {
        var payment = Funded(200m);

        payment.BeginRefundMinusCancellationFee(ContractId, Scheduled.AddHours(-2), Scheduled, FreeBefore, 10m, Now).Value
            .ShouldBeTrue();

        payment.RefundKind.ShouldBe(RefundKind.MinusCancellationFee);
        payment.RefundAmountDue.ShouldBe(180m);
        payment.ContractorShareAmount.ShouldBe(20m);
        payment.ContractorPayoutAmount.ShouldBeNull(); // no payout before the refund succeeded (H)

        payment.RecordRefundSucceeded("refund-ref", Now);

        payment.Status.ShouldBe(EscrowPaymentStatus.PartiallyRefunded);
        payment.ContractorPayoutAmount.ShouldBe(20m);
        payment.DomainEvents.Select(e => e.GetType()).ShouldBe([typeof(CancellationFeeCharged), typeof(EscrowPartiallyRefunded)]);
        payment.DomainEvents.OfType<CancellationFeeCharged>().Single().Fee.ShouldBe(20m);
        var partial = payment.DomainEvents.OfType<EscrowPartiallyRefunded>().Single();
        (partial.RefundedAmount + partial.ContractorShare).ShouldBe(payment.Amount);
    }

    // E: free cancellation is a plain full refund.
    [Fact]
    public void Given_early_cancel_When_refund_minus_fee_succeeds_Then_plain_EscrowRefunded()
    {
        var payment = Funded(200m);

        payment.BeginRefundMinusCancellationFee(ContractId, Scheduled.AddDays(-2), Scheduled, FreeBefore, 10m, Now).Value
            .ShouldBeTrue();
        payment.RefundKind.ShouldBe(RefundKind.Full);
        payment.RecordRefundSucceeded("refund-ref", Now);

        payment.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowRefunded>();
    }

    // E: a fee of 100 % refunds nothing, so no gateway call is needed.
    [Fact]
    public void Given_fee_of_the_whole_amount_When_refund_minus_fee_begins_Then_partially_refunded_at_once()
    {
        var payment = Funded(50m);

        payment.BeginRefundMinusCancellationFee(ContractId, Scheduled.AddHours(-1), Scheduled, FreeBefore, 100m, Now).Value
            .ShouldBeFalse();

        payment.Status.ShouldBe(EscrowPaymentStatus.PartiallyRefunded);
        payment.ContractorPayoutAmount.ShouldBe(50m);
        payment.DomainEvents.OfType<EscrowPartiallyRefunded>().Single().RefundedAmount.ShouldBe(0m);
    }

    // H: a declined partial refund needs an Admin and keeps its parts; the Admin's success completes it the same way.
    [Fact]
    public void Given_partial_refund_declined_When_Admin_records_succeeded_Then_PartiallyRefunded_with_the_same_parts()
    {
        var payment = Funded(200m);
        payment.BeginRefundMinusCancellationFee(ContractId, Scheduled.AddHours(-2), Scheduled, FreeBefore, 10m, Now);
        payment.RecordRefundDeclined("declined", Now);
        payment.Status.ShouldBe(EscrowPaymentStatus.RefundFailed);
        payment.NeedsAdmin.ShouldBeTrue();
        payment.DomainEvents.OfType<EscrowRefundFailed>().Single().Amount.ShouldBe(180m);
        payment.ContractorPayoutAmount.ShouldBeNull();
        payment.ClearDomainEvents();

        payment.RecordAdminSucceeded("provider-refund", hireStillActive: false, Now).IsError.ShouldBeFalse();

        payment.Status.ShouldBe(EscrowPaymentStatus.PartiallyRefunded);
        payment.ContractorPayoutAmount.ShouldBe(20m);
        payment.DomainEvents.OfType<EscrowPartiallyRefunded>().ShouldHaveSingleItem();
    }

    [Fact]
    public void Given_partially_refunded_When_customer_authorizes_again_Then_closed()
    {
        var payment = Funded(50m);
        payment.BeginRefundMinusCancellationFee(ContractId, Scheduled.AddHours(-1), Scheduled, FreeBefore, 100m, Now);

        payment.BeginAuthorization(Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.Closed);
        payment.Release(ContractId, 50m, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotFunded);
    }
}

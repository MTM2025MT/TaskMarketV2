using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Domain.Tests.Finance;

/// <summary>Rows 2.20 FreezeEscrow and 2.23 SplitEscrowFunds, the §9 Frozen rule, and item N (money adds up).</summary>
public class EscrowDisputeTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid ContractId = Guid.NewGuid();

    private static EscrowPayment Funded(decimal amount = 100m)
    {
        var payment = EscrowPayment.Open(ContractId, Guid.NewGuid(), amount, Now).Value;
        payment.RecordAuthorizationSucceeded(1, "auth-1", Now);
        payment.BeginCapture(1, Now);
        payment.RecordCaptureSucceeded(1, "capture-1", Now);
        payment.ClearDomainEvents();
        return payment;
    }

    private static EscrowPayment Frozen(decimal amount = 100m)
    {
        var payment = Funded(amount);
        payment.Freeze(ContractId, Now).Value.ShouldBeTrue();
        payment.ClearDomainEvents();
        return payment;
    }

    [Fact]
    public void Given_funded_When_FreezeEscrow_Then_EscrowFrozen_once()
    {
        var payment = Funded();

        payment.Freeze(ContractId, Now).Value.ShouldBeTrue();
        payment.Freeze(ContractId, Now).Value.ShouldBeFalse();

        payment.Status.ShouldBe(EscrowPaymentStatus.Frozen);
        payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowFrozen>();
        payment.BeginAuthorization(Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.Closed);
    }

    [Fact]
    public void Given_not_funded_When_FreezeEscrow_Then_refused()
    {
        var released = Funded();
        released.Release(ContractId, 100m, Now);

        released.Freeze(ContractId, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotFunded);
        Funded().Freeze(Guid.NewGuid(), Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.OfAnotherContract);
    }

    // §9: while Frozen, release and refund only from a dispute ruling.
    [Fact]
    public void Given_frozen_When_released_or_refunded_without_a_ruling_Then_refused()
    {
        var payment = Frozen();

        payment.Release(ContractId, 100m, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.Frozen);
        payment.BeginFullRefund(ContractId, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.Frozen);
        payment.BeginRefundMinusCancellationFee(ContractId, Now, Now.AddDays(1), TimeSpan.FromHours(24), 10m, Now).FirstError
            .ShouldBe(DomainErrors.EscrowPayment.Frozen);
        payment.Status.ShouldBe(EscrowPaymentStatus.Frozen);
    }

    // M: the ruling's commands accept Frozen and Funded (FreezeEscrow may not have run yet).
    [Fact]
    public void Given_frozen_or_still_funded_When_a_ruling_moves_the_money_Then_allowed()
    {
        var frozen = Frozen();
        frozen.Release(ContractId, 100m, Now, fromDisputeRuling: true).IsError.ShouldBeFalse();
        frozen.Status.ShouldBe(EscrowPaymentStatus.Released);

        var notFrozenYet = Funded();
        notFrozenYet.BeginFullRefund(ContractId, Now, fromDisputeRuling: true).Value.ShouldBeTrue();
        notFrozenYet.Status.ShouldBe(EscrowPaymentStatus.Refunding);

        var frozenRefund = Frozen();
        frozenRefund.BeginFullRefund(ContractId, Now, fromDisputeRuling: true).Value.ShouldBeTrue();
        frozenRefund.RecordRefundSucceeded("refund-1", Now);
        frozenRefund.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        frozenRefund.Freeze(ContractId, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotFunded); // a late freeze changes nothing
    }

    // N: contractor part rounded like D-100, customer part = the rest; they always add up.
    [Theory]
    [InlineData(100.00, 70, 70.00, 30.00)]
    [InlineData(33.33, 50, 16.67, 16.66)]
    [InlineData(99.99, 1, 1.00, 98.99)]
    [InlineData(99.99, 99, 98.99, 1.00)]
    [InlineData(0.03, 50, 0.02, 0.01)]
    public void Given_split_percent_When_split_succeeds_Then_parts_are_rounded_and_add_up(
        decimal amount, int percent, decimal contractorPart, decimal customerPart)
    {
        var payment = Frozen(amount);

        payment.BeginSplit(ContractId, percent, Now).Value.ShouldBeTrue();
        payment.RefundAmountDue.ShouldBe(customerPart);
        payment.RecordRefundSucceeded("refund-1", Now);

        payment.Status.ShouldBe(EscrowPaymentStatus.Split);
        payment.ContractorShareAmount.ShouldBe(contractorPart);
        payment.ContractorPayoutAmount.ShouldBe(contractorPart);
        var split = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowSplit>();
        (split.CustomerPart + split.ContractorPart).ShouldBe(amount);
        EscrowPayment.SplitContractorPart(amount, percent).ShouldBe(contractorPart);
    }

    // N: a customer part of 0.00 needs no gateway call.
    [Fact]
    public void Given_split_whose_customer_part_is_zero_When_begun_Then_split_at_once()
    {
        var payment = Frozen(0.01m);

        payment.BeginSplit(ContractId, 50, Now).Value.ShouldBeFalse();

        payment.Status.ShouldBe(EscrowPaymentStatus.Split);
        payment.ContractorPayoutAmount.ShouldBe(0.01m);
        payment.DomainEvents.OfType<EscrowSplit>().Single().CustomerPart.ShouldBe(0m);
    }

    // N: a contractor part of 0.00 leaves nothing to pay out.
    [Fact]
    public void Given_split_whose_contractor_part_is_zero_Then_no_payout_amount()
    {
        var payment = Frozen(0.01m);

        payment.BeginSplit(ContractId, 1, Now).Value.ShouldBeTrue();
        payment.RecordRefundSucceeded("refund-1", Now);

        payment.ContractorPayoutAmount.ShouldBe(0m);
    }

    [Fact]
    public void Given_split_in_progress_or_done_When_begun_again_Then_resume_or_nothing()
    {
        var payment = Frozen();
        payment.BeginSplit(ContractId, 70, Now).Value.ShouldBeTrue();
        payment.BeginSplit(ContractId, 70, Now).Value.ShouldBeTrue(); // same key
        payment.RecordRefundSucceeded("refund-1", Now);
        payment.ClearDomainEvents();

        payment.BeginSplit(ContractId, 70, Now).Value.ShouldBeFalse();
        payment.DomainEvents.ShouldBeEmpty();
    }
}

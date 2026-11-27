using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Domain.Tests.Finance;

/// <summary>Row 2.24 ReleaseEscrowFunds and the "Released is terminal" rule of spec section 9 (D-098).</summary>
public class EscrowReleaseTests
{
    private const decimal Price = 150m;
    private static readonly DateTime Now = new(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid ContractId = Guid.NewGuid();

    private static EscrowPayment Authorized()
    {
        var payment = EscrowPayment.Open(ContractId, Guid.NewGuid(), Price, Now).Value;
        payment.RecordAuthorizationSucceeded(1, "auth-1", Now);
        payment.ClearDomainEvents();
        return payment;
    }

    private static EscrowPayment Funded()
    {
        var payment = Authorized();
        payment.BeginCapture(1, Now);
        payment.RecordCaptureSucceeded(1, "capture-1", Now);
        payment.ClearDomainEvents();
        return payment;
    }

    // 2.24 System ReleaseEscrowFunds -> EscrowReleased
    [Fact]
    public void Given_funded_escrow_When_Release_Then_EscrowReleased()
    {
        var payment = Funded();

        payment.Release(ContractId, Price, Now).IsError.ShouldBeFalse();

        var evt = payment.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EscrowReleased>();
        evt.Amount.ShouldBe(Price);
        evt.JobContractId.ShouldBe(ContractId);
        payment.Status.ShouldBe(EscrowPaymentStatus.Released);
        payment.ReleasedAtUtc.ShouldBe(Now);
    }

    // D: sent twice is harmless.
    [Fact]
    public void Given_released_escrow_When_Release_again_Then_nothing_happens()
    {
        var payment = Funded();
        payment.Release(ContractId, Price, Now);
        payment.ClearDomainEvents();

        payment.Release(ContractId, Price, Now.AddMinutes(1)).IsError.ShouldBeFalse();

        payment.DomainEvents.ShouldBeEmpty();
        payment.ReleasedAtUtc.ShouldBe(Now);
    }

    // D: the escrow is the source of truth (D-089).
    [Fact]
    public void Given_escrow_not_funded_When_Release_Then_NotFunded()
    {
        var payment = Authorized();

        payment.Release(ContractId, Price, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.NotFunded);
        payment.Status.ShouldBe(EscrowPaymentStatus.Authorized);
    }

    [Fact]
    public void Given_other_contract_or_other_amount_When_Release_Then_error_and_no_change()
    {
        var payment = Funded();

        payment.Release(Guid.NewGuid(), Price, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.OfAnotherContract);
        payment.Release(ContractId, Price + 1, Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.AmountMismatch);

        payment.Status.ShouldBe(EscrowPaymentStatus.Funded);
        payment.DomainEvents.ShouldBeEmpty();
    }

    // Rule: Released is terminal; any further money operation is refused.
    [Fact]
    public void Given_released_escrow_Then_no_new_attempt_void_or_refund()
    {
        var payment = Funded();
        payment.Release(ContractId, Price, Now);
        payment.ClearDomainEvents();

        payment.BeginAuthorization(Now).FirstError.ShouldBe(DomainErrors.EscrowPayment.AlreadyReleased);
        payment.BeginVoid(Now).ShouldBeFalse();
        payment.BeginCapture(1, Now).IsError.ShouldBeTrue();
        payment.RecordRefundSucceeded("refund", Now);
        payment.RecordCaptureConfirmed("capture", hireStillActive: false, Now).ShouldBeFalse();

        payment.Status.ShouldBe(EscrowPaymentStatus.Released);
        payment.DomainEvents.ShouldBeEmpty();
    }
}

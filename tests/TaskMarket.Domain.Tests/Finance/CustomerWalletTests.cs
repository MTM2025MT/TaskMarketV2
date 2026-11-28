using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Domain.Tests.Finance;

/// <summary>Row 2.10 IssueDiscountCredit and the CustomerWallet rules (§9, D-115).</summary>
public class CustomerWalletTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Given_wallet_When_IssueDiscountCredit_Then_DiscountCreditIssued_and_balance_grows()
    {
        var customer = Guid.NewGuid();
        var wallet = CustomerWallet.Open(customer, Now);
        wallet.Balance.ShouldBe(0m);
        wallet.DomainEvents.ShouldBeEmpty();

        wallet.IssueDiscountCredit(Guid.NewGuid(), 50m, Now).Value.ShouldBeTrue();
        wallet.IssueDiscountCredit(Guid.NewGuid(), 25m, Now).Value.ShouldBeTrue();

        wallet.Balance.ShouldBe(75m);
        wallet.Credits.Count.ShouldBe(2);
        var last = wallet.DomainEvents.OfType<DiscountCreditIssued>().Last();
        last.CustomerAccountId.ShouldBe(customer);
        last.Balance.ShouldBe(75m);
    }

    // G: one credit per contract, also when the outbox delivers the no-show twice.
    [Fact]
    public void Given_credit_for_the_contract_When_issued_again_Then_nothing_happens()
    {
        var wallet = CustomerWallet.Open(Guid.NewGuid(), Now);
        var contract = Guid.NewGuid();
        wallet.IssueDiscountCredit(contract, 50m, Now);
        wallet.ClearDomainEvents();

        wallet.IssueDiscountCredit(contract, 50m, Now).Value.ShouldBeFalse();

        wallet.Balance.ShouldBe(50m);
        wallet.DomainEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Given_amount_not_positive_When_IssueDiscountCredit_Then_error(decimal amount)
    {
        var wallet = CustomerWallet.Open(Guid.NewGuid(), Now);

        wallet.IssueDiscountCredit(Guid.NewGuid(), amount, Now).FirstError.ShouldBe(DomainErrors.CustomerWallet.AmountMustBePositive);
        wallet.Balance.ShouldBe(0m);
    }
}

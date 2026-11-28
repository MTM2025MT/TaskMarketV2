using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Finance;

/// <summary>2.10 IssueDiscountCredit (sent by P15 on ContractorNoShow) -> DiscountCreditIssued.</summary>
public sealed record DiscountCreditIssued(
    Guid CustomerWalletId,
    Guid CustomerAccountId,
    Guid JobContractId,
    decimal Amount,
    decimal Balance) : DomainEvent;

/// <summary>One discount credit, given for one contract (D-115). Part of the CustomerWallet aggregate.</summary>
public sealed class DiscountCredit
{
    public Guid Id { get; private set; }
    public Guid CustomerWalletId { get; private set; }

    /// <summary>The contract the credit was given for: unique, so the same no-show never gives a second credit.</summary>
    public Guid JobContractId { get; private set; }

    public decimal Amount { get; private set; }
    public DateTime IssuedAtUtc { get; private set; }

    private DiscountCredit() { } // EF Core

    internal DiscountCredit(Guid customerWalletId, Guid jobContractId, decimal amount, DateTime issuedAtUtc)
    {
        Id = Guid.NewGuid();
        CustomerWalletId = customerWalletId;
        JobContractId = jobContractId;
        Amount = amount;
        IssuedAtUtc = issuedAtUtc;
    }
}

/// <summary>
/// CustomerWallet (spec section 6): the customer's discount credit balance. One per customer, created with the first credit.
/// §9: the balance never goes below 0. Spending the credit on a payment is not built yet (owner choice, D-115).
/// </summary>
public sealed class CustomerWallet : AggregateRoot<Guid>
{
    private readonly List<DiscountCredit> _credits = [];

    public Guid CustomerAccountId { get; private set; }
    public decimal Balance { get; private set; }
    public IReadOnlyList<DiscountCredit> Credits => _credits;

    private CustomerWallet() { } // EF Core

    /// <summary>A wallet with no credit yet. Raises no event: the credit does.</summary>
    public static CustomerWallet Open(Guid customerAccountId, DateTime nowUtc)
    {
        var wallet = new CustomerWallet { Id = Guid.NewGuid(), CustomerAccountId = customerAccountId };
        wallet.MarkCreated(nowUtc);
        return wallet;
    }

    /// <summary>
    /// 2.10 IssueDiscountCredit -> DiscountCreditIssued. At most one credit per contract (item G): a second call for the
    /// same contract does nothing. Returns true when a credit was added.
    /// </summary>
    public ErrorOr<bool> IssueDiscountCredit(Guid jobContractId, decimal amount, DateTime nowUtc)
    {
        if (amount <= 0)
        {
            return DomainErrors.CustomerWallet.AmountMustBePositive;
        }

        if (_credits.Any(c => c.JobContractId == jobContractId))
        {
            return false;
        }

        _credits.Add(new DiscountCredit(Id, jobContractId, amount, nowUtc));
        Balance += amount;
        AddDomainEvent(new DiscountCreditIssued(Id, CustomerAccountId, jobContractId, amount, Balance) { OccurredOnUtc = nowUtc });
        return true;
    }
}

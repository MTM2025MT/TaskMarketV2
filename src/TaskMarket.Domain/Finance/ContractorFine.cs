using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Finance;

public enum ContractorFineStatus
{
    /// <summary>Some of the amount is still open; it is taken from the contractor's next payouts.</summary>
    Open = 1,

    /// <summary>Fully taken from payouts. Terminal.</summary>
    Paid = 2,
}

/// <summary>OpenContractorFine (sent by the policy on ContractorFined, D-124): a fine to be taken from the next payouts.</summary>
public sealed record ContractorFineOpened(Guid ContractorFineId, Guid ContractorProfileId, Guid JobContractId, decimal Amount) : DomainEvent;

/// <summary>Part of a fine was taken from a payout (D-124). <paramref name="OpenAmount"/> is what is left.</summary>
public sealed record ContractorFineCollected(
    Guid ContractorFineId, Guid ContractorProfileId, Guid PayoutId, decimal Amount, decimal OpenAmount) : DomainEvent;

/// <summary>
/// A contractor's fine (owner rule 7, D-124): opened from a ContractorFined penalty, one per contract (unique index), and taken
/// from his next payouts until it is paid. Lives in Finance, next to the payouts that pay it. Until it is paid, the open amount
/// shows on his profile. Not in spec section 6.
/// </summary>
public sealed class ContractorFine : AggregateRoot<Guid>
{
    public Guid ContractorProfileId { get; private set; }
    public Guid JobContractId { get; private set; }
    public decimal Amount { get; private set; }
    public decimal PaidAmount { get; private set; }
    public ContractorFineStatus Status { get; private set; }
    public DateTime? PaidAtUtc { get; private set; }

    public decimal OpenAmount => Amount - PaidAmount;

    private ContractorFine() { } // EF Core

    public static ErrorOr<ContractorFine> Open(Guid contractorProfileId, Guid jobContractId, decimal amount, DateTime nowUtc)
    {
        if (amount <= 0)
        {
            return DomainErrors.ContractorFine.AmountMustBePositive;
        }

        var fine = new ContractorFine
        {
            Id = Guid.NewGuid(),
            ContractorProfileId = contractorProfileId,
            JobContractId = jobContractId,
            Amount = amount,
            Status = ContractorFineStatus.Open,
        };
        fine.MarkCreated(nowUtc);
        fine.AddDomainEvent(new ContractorFineOpened(fine.Id, contractorProfileId, jobContractId, amount) { OccurredOnUtc = nowUtc });
        return fine;
    }

    /// <summary>
    /// Takes up to <paramref name="available"/> from the open amount for <paramref name="payoutId"/> and returns what was taken
    /// (never more than is open, never below 0).
    /// </summary>
    public decimal Collect(decimal available, Guid payoutId, DateTime nowUtc)
    {
        var taken = Math.Min(Math.Max(available, 0m), OpenAmount);
        if (taken <= 0)
        {
            return 0m;
        }

        PaidAmount += taken;
        if (OpenAmount == 0m)
        {
            Status = ContractorFineStatus.Paid;
            PaidAtUtc = nowUtc;
        }

        AddDomainEvent(new ContractorFineCollected(Id, ContractorProfileId, payoutId, taken, OpenAmount) { OccurredOnUtc = nowUtc });
        return taken;
    }
}

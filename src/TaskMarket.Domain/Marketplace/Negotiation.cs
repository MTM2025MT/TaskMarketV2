using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Marketplace;

public enum NegotiationSide
{
    Customer = 1,
    Contractor = 2,
}

/// <summary>One offer in a negotiation: the original offer/bid or a counter. Every offer carries a price and a proposed date.</summary>
public sealed class NegotiationRound
{
    public int Number { get; private set; }
    public NegotiationSide Side { get; private set; }
    public decimal Price { get; private set; }
    public DateTime ProposedDateUtc { get; private set; }
    public DateTime SentAtUtc { get; private set; }
    public bool IsRejected { get; private set; }

    /// <summary>Optional note from the sender (D-059), at most <see cref="Negotiation.MaxNoteLength"/> characters.</summary>
    public string? Note { get; private set; }

    private NegotiationRound() { } // EF Core

    internal NegotiationRound(
        int number, NegotiationSide side, decimal price, DateTime proposedDateUtc, string? note, DateTime sentAtUtc)
    {
        Number = number;
        Side = side;
        Price = price;
        ProposedDateUtc = proposedDateUtc;
        Note = note;
        SentAtUtc = sentAtUtc;
    }

    internal void MarkRejected() => IsRejected = true;
}

/// <summary>
/// Shared negotiation rules of DirectOffer and Bid (spec section 9 "DirectOffer / Bid"):
/// price &gt; 0, proposed date in the future; the side that sent the last offer may send another one only if it
/// improves the price for the other side; only the other side can accept or reject; nothing in a terminal state.
/// </summary>
public abstract class Negotiation : AggregateRoot<Guid>
{
    /// <summary>D-059.</summary>
    public const int MaxNoteLength = 500;

    private readonly List<NegotiationRound> _rounds = [];

    public Guid TaskId { get; private set; }
    public Guid CustomerAccountId { get; private set; }
    public Guid ContractorProfileId { get; private set; }
    public Guid ContractorAccountId { get; private set; }

    /// <summary>Terms of the latest offer.</summary>
    public decimal Price { get; private set; }

    public DateTime ProposedDateUtc { get; private set; }
    public NegotiationSide LastOfferBy { get; private set; }

    /// <summary>Note of the latest offer.</summary>
    public string? Note { get; private set; }

    public IReadOnlyList<NegotiationRound> Rounds => _rounds;

    /// <summary>Accepted, Declined, Expired, NegotiationEnded, Rejected or Withdrawn.</summary>
    public abstract bool IsClosed { get; }

    protected bool HasCounter => _rounds.Count > 1;

    private NegotiationRound LastRound => _rounds[^1];

    /// <summary>Which side the given account is on, or null if it is not a party (D-038 forbids the same account on both sides).</summary>
    public NegotiationSide? SideOf(Guid accountId) =>
        accountId == CustomerAccountId ? NegotiationSide.Customer
        : accountId == ContractorAccountId ? NegotiationSide.Contractor
        : null;

    protected static List<Error> ValidateOpening(
        Guid customerAccountId, Guid contractorAccountId, decimal price, DateTime proposedDateUtc, string? note, DateTime nowUtc)
    {
        var errors = ValidateTerms(price, proposedDateUtc, note, nowUtc);
        if (customerAccountId == contractorAccountId)
        {
            errors.Add(DomainErrors.Negotiation.CannotDealWithOwnTask);
        }

        return errors;
    }

    protected void Open(
        Guid taskId,
        Guid customerAccountId,
        Guid contractorProfileId,
        Guid contractorAccountId,
        NegotiationSide openedBy,
        decimal price,
        DateTime proposedDateUtc,
        string? note,
        DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        TaskId = taskId;
        CustomerAccountId = customerAccountId;
        ContractorProfileId = contractorProfileId;
        ContractorAccountId = contractorAccountId;
        MarkCreated(nowUtc);
        AddRound(openedBy, price, proposedDateUtc, note, nowUtc);
    }

    /// <summary>Checks and records a counter offer from <paramref name="side"/>.</summary>
    protected ErrorOr<Success> AddCounter(
        NegotiationSide side, decimal price, DateTime proposedDateUtc, string? note, DateTime nowUtc)
    {
        if (IsClosed)
        {
            return DomainErrors.Negotiation.Closed;
        }

        var errors = ValidateTerms(price, proposedDateUtc, note, nowUtc);
        if (errors.Count > 0)
        {
            return errors;
        }

        if (LastRound.Side == side && !Improves(side, price, LastRound.Price))
        {
            return DomainErrors.Negotiation.MustImprovePrice;
        }

        AddRound(side, price, proposedDateUtc, note, nowUtc);
        return Result.Success;
    }

    /// <summary>For accepting or declining the original offer/bid: it must be open and not countered yet.</summary>
    protected ErrorOr<Success> EnsureOriginalOpen()
    {
        if (IsClosed)
        {
            return DomainErrors.Negotiation.Closed;
        }

        return HasCounter ? DomainErrors.Negotiation.AlreadyCountered : Result.Success;
    }

    /// <summary>For accepting or rejecting a counter: there is an open counter and <paramref name="side"/> did not send it.</summary>
    protected ErrorOr<Success> EnsureCanRespondToCounter(NegotiationSide side)
    {
        if (IsClosed)
        {
            return DomainErrors.Negotiation.Closed;
        }

        if (!HasCounter || LastRound.IsRejected)
        {
            return DomainErrors.Negotiation.NoOpenCounter;
        }

        return LastRound.Side == side ? DomainErrors.Negotiation.NotYourTurn : Result.Success;
    }

    protected ErrorOr<Success> EnsureNotClosed() =>
        IsClosed ? DomainErrors.Negotiation.Closed : Result.Success;

    protected void RejectLastRound(DateTime nowUtc)
    {
        LastRound.MarkRejected();
        Touch(nowUtc);
    }

    private void AddRound(NegotiationSide side, decimal price, DateTime proposedDateUtc, string? note, DateTime nowUtc)
    {
        var cleanNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        _rounds.Add(new NegotiationRound(_rounds.Count + 1, side, price, proposedDateUtc, cleanNote, nowUtc));
        Price = price;
        ProposedDateUtc = proposedDateUtc;
        LastOfferBy = side;
        Note = cleanNote;
        Touch(nowUtc);
    }

    /// <summary>Contractor must lower the price, customer must raise it.</summary>
    private static bool Improves(NegotiationSide side, decimal newPrice, decimal lastPrice) =>
        side == NegotiationSide.Contractor ? newPrice < lastPrice : newPrice > lastPrice;

    private static List<Error> ValidateTerms(decimal price, DateTime proposedDateUtc, string? note, DateTime nowUtc)
    {
        var errors = new List<Error>();
        if (note is not null && note.Trim().Length > MaxNoteLength)
        {
            errors.Add(DomainErrors.Negotiation.NoteTooLong);
        }

        if (price <= 0)
        {
            errors.Add(DomainErrors.Negotiation.PriceMustBePositive);
        }

        if (proposedDateUtc <= nowUtc)
        {
            errors.Add(DomainErrors.Negotiation.ProposedDateMustBeInFuture);
        }

        return errors;
    }
}

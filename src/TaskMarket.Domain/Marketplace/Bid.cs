using ErrorOr;

namespace TaskMarket.Domain.Marketplace;

public enum BidStatus
{
    Submitted = 1,
    Countered = 2,
    Accepted = 3,
    Withdrawn = 4,
    Rejected = 5,
    NegotiationEnded = 6,
}

/// <summary>A contractor's bid on a published task and its negotiation (rows 1.12 to 1.19).</summary>
public sealed class Bid : Negotiation
{
    public BidStatus Status { get; private set; }

    /// <summary>The task's bidding round the bid belongs to (D-038).</summary>
    public int BiddingRound { get; private set; }

    public override bool IsClosed => Status is BidStatus.Accepted or BidStatus.Withdrawn
        or BidStatus.Rejected or BidStatus.NegotiationEnded;

    private Bid() { } // EF Core

    /// <summary>
    /// 1.12 Contractor SubmitBid -> BidSubmitted. The caller checks that the task is open for bidding, the contractor
    /// is available, and has no other open bid on the task (D-038).
    /// </summary>
    public static ErrorOr<Bid> Submit(
        Guid taskId,
        int biddingRound,
        Guid customerAccountId,
        Guid contractorProfileId,
        Guid contractorAccountId,
        decimal price,
        DateTime proposedDateUtc,
        string? note,
        DateTime nowUtc)
    {
        var errors = ValidateOpening(customerAccountId, contractorAccountId, price, proposedDateUtc, note, nowUtc);
        if (errors.Count > 0)
        {
            return errors;
        }

        var bid = new Bid { Status = BidStatus.Submitted, BiddingRound = biddingRound };
        bid.Open(taskId, customerAccountId, contractorProfileId, contractorAccountId, NegotiationSide.Contractor,
            price, proposedDateUtc, note, nowUtc);
        bid.AddDomainEvent(new BidSubmitted(bid.Id, taskId, biddingRound, customerAccountId, contractorProfileId,
            contractorAccountId, price, proposedDateUtc, bid.Note)
        { OccurredOnUtc = nowUtc });
        return bid;
    }

    /// <summary>1.13 Contractor WithdrawBid -> BidWithdrawn.</summary>
    public ErrorOr<Success> Withdraw(DateTime nowUtc)
    {
        var check = EnsureNotClosed();
        if (check.IsError)
        {
            return check.Errors;
        }

        Status = BidStatus.Withdrawn;
        Touch(nowUtc);
        AddDomainEvent(new BidWithdrawn(Id, TaskId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.14 Customer or Contractor SubmitCounterBid -> CounterBidSubmitted.</summary>
    public ErrorOr<Success> SubmitCounter(
        NegotiationSide side, decimal price, DateTime proposedDateUtc, string? note, DateTime nowUtc)
    {
        var added = AddCounter(side, price, proposedDateUtc, note, nowUtc);
        if (added.IsError)
        {
            return added.Errors;
        }

        Status = BidStatus.Countered;
        AddDomainEvent(new CounterBidSubmitted(Id, TaskId, side, price, proposedDateUtc, Note) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.15 AcceptCounterBid (the side that did not send the last offer) -> CounterBidAccepted.</summary>
    public ErrorOr<Success> AcceptCounter(NegotiationSide side, DateTime nowUtc)
    {
        var check = EnsureCanRespondToCounter(side);
        if (check.IsError)
        {
            return check.Errors;
        }

        Status = BidStatus.Accepted;
        Touch(nowUtc);
        AddDomainEvent(new CounterBidAccepted(Id, TaskId, BiddingRound, CustomerAccountId, ContractorProfileId,
            ContractorAccountId, Price, ProposedDateUtc)
        { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.16 RejectCounterBid (the side that did not send the last offer) -> CounterBidRejected. Negotiation continues.</summary>
    public ErrorOr<Success> RejectCounter(NegotiationSide side, DateTime nowUtc)
    {
        var check = EnsureCanRespondToCounter(side);
        if (check.IsError)
        {
            return check.Errors;
        }

        RejectLastRound(nowUtc);
        AddDomainEvent(new CounterBidRejected(Id, TaskId, side) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.17 Customer or Contractor EndBidNegotiation -> BidNegotiationEnded (this bid only).</summary>
    public ErrorOr<Success> EndNegotiation(NegotiationSide side, DateTime nowUtc)
    {
        var check = EnsureNotClosed();
        if (check.IsError)
        {
            return check.Errors;
        }

        Status = BidStatus.NegotiationEnded;
        Touch(nowUtc);
        AddDomainEvent(new BidNegotiationEnded(Id, TaskId, side) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.18 Customer AcceptBid -> BidAccepted. Only the original, uncountered bid (D-042).</summary>
    public ErrorOr<Success> Accept(DateTime nowUtc)
    {
        var check = EnsureOriginalOpen();
        if (check.IsError)
        {
            return check.Errors;
        }

        Status = BidStatus.Accepted;
        Touch(nowUtc);
        AddDomainEvent(new BidAccepted(Id, TaskId, BiddingRound, CustomerAccountId, ContractorProfileId,
            ContractorAccountId, Price, ProposedDateUtc)
        { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.19 System RejectOtherBids -> BidRejected for this bid. Does nothing if the bid is already closed.</summary>
    public ErrorOr<Success> Reject(DateTime nowUtc)
    {
        if (IsClosed)
        {
            return Result.Success;
        }

        Status = BidStatus.Rejected;
        Touch(nowUtc);
        AddDomainEvent(new BidRejected(Id, TaskId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }
}

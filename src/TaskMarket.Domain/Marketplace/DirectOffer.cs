using ErrorOr;

namespace TaskMarket.Domain.Marketplace;

public enum DirectOfferStatus
{
    Sent = 1,
    Countered = 2,
    Accepted = 3,
    Declined = 4,
    Expired = 5,
    NegotiationEnded = 6,
}

/// <summary>A customer's direct offer to one contractor and its negotiation (rows 1.2 to 1.9).</summary>
public sealed class DirectOffer : Negotiation
{
    public DirectOfferStatus Status { get; private set; }

    /// <summary>First time the contractor acted on the offer. P4 expires the offer only if this is still null.</summary>
    public DateTime? ContractorRespondedAtUtc { get; private set; }

    public override bool IsClosed => Status is DirectOfferStatus.Accepted or DirectOfferStatus.Declined
        or DirectOfferStatus.Expired or DirectOfferStatus.NegotiationEnded;

    private DirectOffer() { } // EF Core

    /// <summary>
    /// 1.2 Customer SendDirectOffer -> DirectOfferSent. The caller also reserves the task (D-035) and checks that the
    /// contractor is available for matching.
    /// </summary>
    public static ErrorOr<DirectOffer> Send(
        Guid taskId,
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

        var offer = new DirectOffer { Status = DirectOfferStatus.Sent };
        offer.Open(taskId, customerAccountId, contractorProfileId, contractorAccountId, NegotiationSide.Customer,
            price, proposedDateUtc, note, nowUtc);
        offer.AddDomainEvent(new DirectOfferSent(offer.Id, taskId, customerAccountId, contractorProfileId,
            contractorAccountId, price, proposedDateUtc, offer.Note)
        { OccurredOnUtc = nowUtc });
        return offer;
    }

    /// <summary>1.3 Contractor AcceptDirectOffer -> DirectOfferAccepted. Only the original, uncountered offer (D-042).</summary>
    public ErrorOr<Success> Accept(DateTime nowUtc)
    {
        var check = EnsureOriginalOpen();
        if (check.IsError)
        {
            return check.Errors;
        }

        Status = DirectOfferStatus.Accepted;
        MarkContractorResponded(nowUtc);
        AddDomainEvent(new DirectOfferAccepted(Id, TaskId, CustomerAccountId, ContractorProfileId, ContractorAccountId,
            Price, ProposedDateUtc)
        { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.4 Contractor DeclineDirectOffer -> DirectOfferDeclined. Only the original, uncountered offer (D-042).</summary>
    public ErrorOr<Success> Decline(DateTime nowUtc)
    {
        var check = EnsureOriginalOpen();
        if (check.IsError)
        {
            return check.Errors;
        }

        Status = DirectOfferStatus.Declined;
        MarkContractorResponded(nowUtc);
        AddDomainEvent(new DirectOfferDeclined(Id, TaskId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// 1.5 System ExpireDirectOffer -> DirectOfferExpired. Does nothing if the contractor already responded,
    /// the offer is closed, or the response timeout has not passed yet.
    /// </summary>
    public ErrorOr<Success> Expire(TimeSpan offerResponseTimeout, DateTime nowUtc)
    {
        if (IsClosed || ContractorRespondedAtUtc is not null || nowUtc < CreatedAtUtc + offerResponseTimeout)
        {
            return Result.Success;
        }

        Status = DirectOfferStatus.Expired;
        Touch(nowUtc);
        AddDomainEvent(new DirectOfferExpired(Id, TaskId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.6 Customer or Contractor SubmitCounterOffer -> CounterOfferSubmitted.</summary>
    public ErrorOr<Success> SubmitCounter(
        NegotiationSide side, decimal price, DateTime proposedDateUtc, string? note, DateTime nowUtc)
    {
        var added = AddCounter(side, price, proposedDateUtc, note, nowUtc);
        if (added.IsError)
        {
            return added.Errors;
        }

        Status = DirectOfferStatus.Countered;
        MarkRespondedIfContractor(side, nowUtc);
        AddDomainEvent(new CounterOfferSubmitted(Id, TaskId, side, price, proposedDateUtc, Note) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.7 AcceptCounterOffer (the side that did not send the last offer) -> CounterOfferAccepted.</summary>
    public ErrorOr<Success> AcceptCounter(NegotiationSide side, DateTime nowUtc)
    {
        var check = EnsureCanRespondToCounter(side);
        if (check.IsError)
        {
            return check.Errors;
        }

        Status = DirectOfferStatus.Accepted;
        MarkRespondedIfContractor(side, nowUtc);
        AddDomainEvent(new CounterOfferAccepted(Id, TaskId, CustomerAccountId, ContractorProfileId, ContractorAccountId,
            Price, ProposedDateUtc)
        { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.8 RejectCounterOffer (the side that did not send the last offer) -> CounterOfferRejected. Negotiation continues.</summary>
    public ErrorOr<Success> RejectCounter(NegotiationSide side, DateTime nowUtc)
    {
        var check = EnsureCanRespondToCounter(side);
        if (check.IsError)
        {
            return check.Errors;
        }

        RejectLastRound(nowUtc);
        MarkRespondedIfContractor(side, nowUtc);
        AddDomainEvent(new CounterOfferRejected(Id, TaskId, side) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>1.9 Customer or Contractor EndDirectOfferNegotiation -> DirectOfferNegotiationEnded.</summary>
    public ErrorOr<Success> EndNegotiation(NegotiationSide side, DateTime nowUtc)
    {
        var check = EnsureNotClosed();
        if (check.IsError)
        {
            return check.Errors;
        }

        Status = DirectOfferStatus.NegotiationEnded;
        MarkRespondedIfContractor(side, nowUtc);
        AddDomainEvent(new DirectOfferNegotiationEnded(Id, TaskId, side) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    private void MarkRespondedIfContractor(NegotiationSide side, DateTime nowUtc)
    {
        if (side == NegotiationSide.Contractor)
        {
            MarkContractorResponded(nowUtc);
        }
        else
        {
            Touch(nowUtc);
        }
    }

    private void MarkContractorResponded(DateTime nowUtc)
    {
        ContractorRespondedAtUtc ??= nowUtc;
        Touch(nowUtc);
    }
}

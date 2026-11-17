using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Marketplace;

/// <summary>1.12 SubmitBid (triggers P3).</summary>
public sealed record BidSubmitted(
    Guid BidId,
    Guid TaskId,
    int BiddingRound,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ProposedDateUtc,
    string? Note) : DomainEvent;

/// <summary>1.13 WithdrawBid.</summary>
public sealed record BidWithdrawn(Guid BidId, Guid TaskId) : DomainEvent;

/// <summary>1.14 SubmitCounterBid.</summary>
public sealed record CounterBidSubmitted(
    Guid BidId,
    Guid TaskId,
    NegotiationSide By,
    decimal Price,
    DateTime ProposedDateUtc,
    string? Note) : DomainEvent;

/// <summary>1.15 AcceptCounterBid (triggers P7, P8). Carries the agreed terms.</summary>
public sealed record CounterBidAccepted(
    Guid BidId,
    Guid TaskId,
    int BiddingRound,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ProposedDateUtc) : DomainEvent;

/// <summary>1.16 RejectCounterBid. The negotiation continues.</summary>
public sealed record CounterBidRejected(Guid BidId, Guid TaskId, NegotiationSide By) : DomainEvent;

/// <summary>1.17 EndBidNegotiation (this bid only, not the task).</summary>
public sealed record BidNegotiationEnded(Guid BidId, Guid TaskId, NegotiationSide By) : DomainEvent;

/// <summary>1.18 AcceptBid (triggers P7, P8). Carries the agreed terms.</summary>
public sealed record BidAccepted(
    Guid BidId,
    Guid TaskId,
    int BiddingRound,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ProposedDateUtc) : DomainEvent;

/// <summary>1.19 RejectOtherBids: one per other bid.</summary>
public sealed record BidRejected(Guid BidId, Guid TaskId) : DomainEvent;

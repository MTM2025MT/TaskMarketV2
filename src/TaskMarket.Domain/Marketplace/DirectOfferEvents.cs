using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Marketplace;

/// <summary>1.2 SendDirectOffer (triggers P3, P4).</summary>
public sealed record DirectOfferSent(
    Guid DirectOfferId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ProposedDateUtc,
    string? Note) : DomainEvent;

/// <summary>1.3 AcceptDirectOffer (triggers P7). Carries the agreed terms.</summary>
public sealed record DirectOfferAccepted(
    Guid DirectOfferId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ProposedDateUtc) : DomainEvent;

/// <summary>1.4 DeclineDirectOffer (triggers P9).</summary>
public sealed record DirectOfferDeclined(Guid DirectOfferId, Guid TaskId) : DomainEvent;

/// <summary>1.5 ExpireDirectOffer (triggers P9).</summary>
public sealed record DirectOfferExpired(Guid DirectOfferId, Guid TaskId) : DomainEvent;

/// <summary>1.6 SubmitCounterOffer.</summary>
public sealed record CounterOfferSubmitted(
    Guid DirectOfferId,
    Guid TaskId,
    NegotiationSide By,
    decimal Price,
    DateTime ProposedDateUtc,
    string? Note) : DomainEvent;

/// <summary>1.7 AcceptCounterOffer (triggers P7). Carries the agreed terms.</summary>
public sealed record CounterOfferAccepted(
    Guid DirectOfferId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ProposedDateUtc) : DomainEvent;

/// <summary>1.8 RejectCounterOffer. The negotiation continues.</summary>
public sealed record CounterOfferRejected(Guid DirectOfferId, Guid TaskId, NegotiationSide By) : DomainEvent;

/// <summary>1.9 EndDirectOfferNegotiation (triggers P9).</summary>
public sealed record DirectOfferNegotiationEnded(Guid DirectOfferId, Guid TaskId, NegotiationSide By) : DomainEvent;

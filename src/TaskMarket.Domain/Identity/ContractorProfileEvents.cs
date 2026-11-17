using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Identity;

public sealed record ProfileSubmitted(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

public sealed record ContractorIdentityVerified(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

public sealed record ContractorIdentityRejected(Guid ContractorProfileId, Guid UserAccountId, string Reason) : DomainEvent;

public sealed record ContractorActivated(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

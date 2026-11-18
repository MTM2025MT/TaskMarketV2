using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Identity;

public sealed record ProfileSubmitted(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

public sealed record ContractorIdentityVerified(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

public sealed record ContractorIdentityRejected(Guid ContractorProfileId, Guid UserAccountId, string Reason) : DomainEvent;

public sealed record ContractorActivated(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

/// <summary>UpdateContractorProfile (D-057, not in spec section 7).</summary>
public sealed record ContractorProfileUpdated(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

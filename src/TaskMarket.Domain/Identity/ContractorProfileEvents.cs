using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Identity;

public sealed record ProfileSubmitted(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

public sealed record ContractorIdentityVerified(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

public sealed record ContractorIdentityRejected(Guid ContractorProfileId, Guid UserAccountId, string Reason) : DomainEvent;

public sealed record ContractorActivated(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

/// <summary>UpdateContractorProfile (D-057, not in spec section 7).</summary>
public sealed record ContractorProfileUpdated(Guid ContractorProfileId, Guid UserAccountId) : DomainEvent;

/// <summary>2.9 PenalizeContractor, first step of the ladder (owner rule 6: one penalty per contract, D-123).</summary>
public sealed record ContractorWarned(Guid ContractorProfileId, Guid UserAccountId, Guid JobContractId, int PenaltyCount) : DomainEvent;

/// <summary>2.9 PenalizeContractor, steps 2–5: a fine of <paramref name="Amount"/>, taken from his next payouts (D-124).</summary>
public sealed record ContractorFined(
    Guid ContractorProfileId, Guid UserAccountId, Guid JobContractId, int PenaltyCount, decimal Amount) : DomainEvent;

/// <summary>2.9 PenalizeContractor, step 6 and later: suspended until an Admin lifts it (D-125).</summary>
public sealed record ContractorSuspended(
    Guid ContractorProfileId, Guid UserAccountId, Guid JobContractId, int PenaltyCount, DateTime SuspendedAtUtc) : DomainEvent;

/// <summary>LiftContractorSuspension (Admin, D-125; not in spec section 7). PenaltyCount is not reset.</summary>
public sealed record ContractorSuspensionLifted(Guid ContractorProfileId, Guid UserAccountId, Guid AdminAccountId) : DomainEvent;

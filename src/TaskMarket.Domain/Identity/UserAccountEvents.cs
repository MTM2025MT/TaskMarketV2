using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Identity;

public sealed record AccountRegistered(Guid UserAccountId, int IdentityUserId, string Email) : DomainEvent;

public sealed record VerificationTokenSent(Guid UserAccountId, string Email, DateTime ExpiresAtUtc) : DomainEvent;

public sealed record UserConfirmed(Guid UserAccountId) : DomainEvent;

public sealed record VerificationTokenExpired(Guid UserAccountId) : DomainEvent;

/// <summary>UpdateMyAccount (D-061, not in spec section 7). Carries no personal data.</summary>
public sealed record UserAccountUpdated(Guid UserAccountId) : DomainEvent;

using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Identity;

public sealed record AccountRegistered(Guid UserAccountId, int IdentityUserId, string Email) : DomainEvent;

public sealed record VerificationTokenSent(Guid UserAccountId, string Email, DateTime ExpiresAtUtc) : DomainEvent;

public sealed record UserConfirmed(Guid UserAccountId) : DomainEvent;

public sealed record VerificationTokenExpired(Guid UserAccountId) : DomainEvent;

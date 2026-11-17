using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Identity;

/// <summary>
/// Domain state of a registered person. ASP.NET Core Identity only handles password and login;
/// this aggregate owns registration, verification token and confirmation (spec rows 0.1 to 0.4).
/// </summary>
public sealed class UserAccount : AggregateRoot<Guid>
{
    public int IdentityUserId { get; private set; }
    public string Email { get; private set; } = null!;
    public DateTime RegisteredAtUtc { get; private set; }
    public bool IsConfirmed { get; private set; }
    public DateTime? ConfirmedAtUtc { get; private set; }
    public DateTime? VerificationTokenExpiresAtUtc { get; private set; }

    private UserAccount() { } // EF Core

    /// <summary>0.1 RegisterAccount -> AccountRegistered.</summary>
    public static UserAccount Register(int identityUserId, string email, DateTime nowUtc)
    {
        var account = new UserAccount
        {
            Id = Guid.NewGuid(),
            IdentityUserId = identityUserId,
            Email = email,
            RegisteredAtUtc = nowUtc,
        };

        account.AddDomainEvent(new AccountRegistered(account.Id, identityUserId, email) { OccurredOnUtc = nowUtc });
        return account;
    }

    /// <summary>
    /// Creates an already confirmed account without raising events. Used only by startup seeding
    /// (the Admin account), never by user commands.
    /// </summary>
    public static UserAccount CreatePreconfirmed(int identityUserId, string email, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        IdentityUserId = identityUserId,
        Email = email,
        RegisteredAtUtc = nowUtc,
        IsConfirmed = true,
        ConfirmedAtUtc = nowUtc,
    };

    public bool HasValidVerificationToken(DateTime nowUtc) =>
        VerificationTokenExpiresAtUtc is { } expiresAt && nowUtc <= expiresAt;

    /// <summary>0.2 SendVerificationToken (System) -> VerificationTokenSent.</summary>
    public ErrorOr<Success> SendVerificationToken(DateTime expiresAtUtc, DateTime nowUtc) =>
        IssueVerificationToken(expiresAtUtc, nowUtc);

    /// <summary>0.4 ResendVerificationToken -> VerificationTokenSent. Only for unconfirmed accounts.</summary>
    public ErrorOr<Success> ResendVerificationToken(DateTime expiresAtUtc, DateTime nowUtc) =>
        IssueVerificationToken(expiresAtUtc, nowUtc);

    /// <summary>
    /// 0.3 ConfirmUserAccount -> UserConfirmed, or VerificationTokenExpired.
    /// Allowed only if not confirmed and the token is not expired; otherwise VerificationTokenExpired is raised
    /// and an error is returned. The caller must still save the aggregate so the event reaches the outbox.
    /// </summary>
    public ErrorOr<Success> Confirm(DateTime nowUtc)
    {
        if (IsConfirmed)
        {
            return DomainErrors.UserAccount.AlreadyConfirmed;
        }

        if (!HasValidVerificationToken(nowUtc))
        {
            AddDomainEvent(new VerificationTokenExpired(Id) { OccurredOnUtc = nowUtc });
            return DomainErrors.UserAccount.VerificationTokenExpired;
        }

        IsConfirmed = true;
        ConfirmedAtUtc = nowUtc;
        VerificationTokenExpiresAtUtc = null;
        AddDomainEvent(new UserConfirmed(Id) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    private ErrorOr<Success> IssueVerificationToken(DateTime expiresAtUtc, DateTime nowUtc)
    {
        if (IsConfirmed)
        {
            return DomainErrors.UserAccount.AlreadyConfirmed;
        }

        VerificationTokenExpiresAtUtc = expiresAtUtc;
        AddDomainEvent(new VerificationTokenSent(Id, Email, expiresAtUtc) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }
}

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
    public string FirstName { get; private set; } = null!;
    public string LastName { get; private set; } = null!;

    /// <summary>Required on registration (D-053); null only for seeded accounts. Shown to a contractor only after hire.</summary>
    public string? PhoneNumber { get; private set; }

    public DateTime RegisteredAtUtc { get; private set; }
    public bool IsConfirmed { get; private set; }
    public DateTime? ConfirmedAtUtc { get; private set; }
    public DateTime? VerificationTokenExpiresAtUtc { get; private set; }

    private UserAccount() { } // EF Core

    /// <summary>0.1 RegisterAccount -> AccountRegistered. First name, last name and phone are required (D-052, D-053).</summary>
    public static ErrorOr<UserAccount> Register(
        int identityUserId, string email, string firstName, string lastName, string phoneNumber, DateTime nowUtc)
    {
        var errors = ValidateDetails(firstName, lastName, phoneNumber);
        if (errors.Count > 0)
        {
            return errors;
        }

        var account = new UserAccount
        {
            Id = Guid.NewGuid(),
            IdentityUserId = identityUserId,
            Email = email,
            FirstName = firstName.Trim(),
            LastName = lastName.Trim(),
            PhoneNumber = phoneNumber.Trim(),
            RegisteredAtUtc = nowUtc,
        };
        account.MarkCreated(nowUtc);

        account.AddDomainEvent(new AccountRegistered(account.Id, identityUserId, email) { OccurredOnUtc = nowUtc });
        return account;
    }

    /// <summary>
    /// Creates an already confirmed account without raising events. Used only by startup seeding
    /// (the Admin account), never by user commands.
    /// </summary>
    public static UserAccount CreatePreconfirmed(
        int identityUserId, string email, string firstName, string lastName, string? phoneNumber, DateTime nowUtc)
    {
        var account = new UserAccount
        {
            Id = Guid.NewGuid(),
            IdentityUserId = identityUserId,
            Email = email,
            FirstName = firstName,
            LastName = lastName,
            PhoneNumber = phoneNumber,
            RegisteredAtUtc = nowUtc,
            IsConfirmed = true,
            ConfirmedAtUtc = nowUtc,
        };
        account.MarkCreated(nowUtc);
        return account;
    }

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

    /// <summary>UpdateMyAccount -> UserAccountUpdated (D-061, not in spec section 7).</summary>
    public ErrorOr<Success> UpdateDetails(string firstName, string lastName, string phoneNumber, DateTime nowUtc)
    {
        var errors = ValidateDetails(firstName, lastName, phoneNumber);
        if (errors.Count > 0)
        {
            return errors;
        }

        FirstName = firstName.Trim();
        LastName = lastName.Trim();
        PhoneNumber = phoneNumber.Trim();
        AddDomainEvent(new UserAccountUpdated(Id) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    private static List<Error> ValidateDetails(string firstName, string lastName, string phoneNumber)
    {
        var errors = new List<Error>();
        if (string.IsNullOrWhiteSpace(firstName))
        {
            errors.Add(DomainErrors.UserAccount.FirstNameRequired);
        }

        if (string.IsNullOrWhiteSpace(lastName))
        {
            errors.Add(DomainErrors.UserAccount.LastNameRequired);
        }

        if (string.IsNullOrWhiteSpace(phoneNumber))
        {
            errors.Add(DomainErrors.UserAccount.PhoneNumberRequired);
        }

        return errors;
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

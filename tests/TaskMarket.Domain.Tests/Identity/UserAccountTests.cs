using ErrorOr;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Domain.Tests.Identity;

/// <summary>Rows 0.1 to 0.4 and the UserAccount rules of spec section 9.</summary>
public class UserAccountTests
{
    private static readonly DateTime Now = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(24);

    private static UserAccount NewAccount()
    {
        var account = UserAccount.Register(42, "customer@example.com", Now);
        account.ClearDomainEvents();
        return account;
    }

    private static UserAccount AccountWithTokenSent()
    {
        var account = NewAccount();
        account.SendVerificationToken(Now + TokenLifetime, Now);
        account.ClearDomainEvents();
        return account;
    }

    private static UserAccount ConfirmedAccount()
    {
        var account = AccountWithTokenSent();
        account.Confirm(Now.AddHours(1));
        account.ClearDomainEvents();
        return account;
    }

    // 0.1 Guest RegisterAccount -> AccountRegistered
    [Fact]
    public void Given_guest_When_RegisterAccount_Then_AccountRegistered()
    {
        var account = UserAccount.Register(42, "customer@example.com", Now);

        var evt = account.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<AccountRegistered>();
        evt.UserAccountId.ShouldBe(account.Id);
        evt.IdentityUserId.ShouldBe(42);
        evt.Email.ShouldBe("customer@example.com");
        evt.OccurredOnUtc.ShouldBe(Now);
        account.IsConfirmed.ShouldBeFalse();
        account.Id.ShouldNotBe(Guid.Empty);
    }

    // 0.2 System SendVerificationToken -> VerificationTokenSent
    [Fact]
    public void Given_unconfirmed_account_When_SendVerificationToken_Then_VerificationTokenSent()
    {
        var account = NewAccount();

        var result = account.SendVerificationToken(Now + TokenLifetime, Now);

        result.IsError.ShouldBeFalse();
        var evt = account.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<VerificationTokenSent>();
        evt.ExpiresAtUtc.ShouldBe(Now + TokenLifetime);
        account.VerificationTokenExpiresAtUtc.ShouldBe(Now + TokenLifetime);
    }

    [Fact]
    public void Given_confirmed_account_When_SendVerificationToken_Then_error_and_no_event()
    {
        var account = ConfirmedAccount();

        var result = account.SendVerificationToken(Now + TokenLifetime, Now);

        result.FirstError.ShouldBe(DomainErrors.UserAccount.AlreadyConfirmed);
        account.DomainEvents.ShouldBeEmpty();
    }

    // 0.3 Guest ConfirmUserAccount -> UserConfirmed
    [Fact]
    public void Given_unconfirmed_account_with_valid_token_When_ConfirmUserAccount_Then_UserConfirmed()
    {
        var account = AccountWithTokenSent();

        var result = account.Confirm(Now.AddHours(23));

        result.IsError.ShouldBeFalse();
        account.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<UserConfirmed>().UserAccountId.ShouldBe(account.Id);
        account.IsConfirmed.ShouldBeTrue();
        account.ConfirmedAtUtc.ShouldBe(Now.AddHours(23));
    }

    [Fact]
    public void Given_token_exactly_at_expiry_When_ConfirmUserAccount_Then_UserConfirmed()
    {
        var account = AccountWithTokenSent();

        account.Confirm(Now + TokenLifetime).IsError.ShouldBeFalse();

        account.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<UserConfirmed>();
    }

    // 0.3 Guest ConfirmUserAccount -> VerificationTokenExpired
    [Fact]
    public void Given_expired_token_When_ConfirmUserAccount_Then_VerificationTokenExpired_event_and_error()
    {
        var account = AccountWithTokenSent();

        var result = account.Confirm(Now + TokenLifetime + TimeSpan.FromSeconds(1));

        result.FirstError.ShouldBe(DomainErrors.UserAccount.VerificationTokenExpired);
        account.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<VerificationTokenExpired>().UserAccountId.ShouldBe(account.Id);
        account.IsConfirmed.ShouldBeFalse();
    }

    [Fact]
    public void Given_no_token_sent_When_ConfirmUserAccount_Then_VerificationTokenExpired()
    {
        var account = NewAccount();

        var result = account.Confirm(Now);

        result.FirstError.ShouldBe(DomainErrors.UserAccount.VerificationTokenExpired);
        account.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<VerificationTokenExpired>();
    }

    [Fact]
    public void Given_confirmed_account_When_ConfirmUserAccount_Then_error_and_no_event()
    {
        var account = ConfirmedAccount();

        var result = account.Confirm(Now.AddHours(2));

        result.FirstError.ShouldBe(DomainErrors.UserAccount.AlreadyConfirmed);
        result.FirstError.Type.ShouldBe(ErrorType.Conflict);
        account.DomainEvents.ShouldBeEmpty();
    }

    // 0.4 Guest ResendVerificationToken -> VerificationTokenSent
    [Fact]
    public void Given_unconfirmed_account_with_expired_token_When_ResendVerificationToken_Then_VerificationTokenSent_with_new_expiry()
    {
        var account = AccountWithTokenSent();
        var later = Now.AddDays(3);

        var result = account.ResendVerificationToken(later + TokenLifetime, later);

        result.IsError.ShouldBeFalse();
        account.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<VerificationTokenSent>().ExpiresAtUtc.ShouldBe(later + TokenLifetime);
        account.Confirm(later.AddHours(1)).IsError.ShouldBeFalse();
    }

    [Fact]
    public void Given_confirmed_account_When_ResendVerificationToken_Then_error_and_no_event()
    {
        var account = ConfirmedAccount();

        var result = account.ResendVerificationToken(Now.AddDays(2), Now.AddDays(1));

        result.FirstError.ShouldBe(DomainErrors.UserAccount.AlreadyConfirmed);
        account.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void CreatePreconfirmed_raises_no_events()
    {
        var account = UserAccount.CreatePreconfirmed(1, "admin@example.com", Now);

        account.IsConfirmed.ShouldBeTrue();
        account.DomainEvents.ShouldBeEmpty();
    }
}

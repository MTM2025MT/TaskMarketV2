using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;

namespace TaskMarket.Api.IntegrationTests.Identity;

/// <summary>Phase 1 "Done when": a user can register, confirm, log in and refresh.</summary>
[Collection(ApiCollection.Name)]
public sealed class AccountFlowTests(TaskMarketApiFactory factory) : IDisposable
{
    public void Dispose() => factory.Clock.Reset();

    [Fact]
    public async Task User_can_register_confirm_login_and_refresh()
    {
        var client = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("customer");

        // 0.1 Register
        var register = await client.PostAsJsonAsync("/api/auth/register", TaskMarketApiFactory.Registration(email, TaskMarketApiFactory.DefaultPassword));
        register.StatusCode.ShouldBe(HttpStatusCode.Created);
        var accountId = (await register.Content.ReadFromJsonAsync<RegisterResponse>())!.UserAccountId;

        // Not confirmed yet -> login refused
        var earlyLogin = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, TaskMarketApiFactory.DefaultPassword));
        earlyLogin.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // P1 runs from the outbox -> 0.2 SendVerificationToken -> email
        await factory.DrainOutboxAsync();
        var (linkAccountId, token) = factory.Emails.LastVerificationLink(email);
        linkAccountId.ShouldBe(accountId);

        // 0.3 Confirm
        var confirm = await client.PostAsJsonAsync("/api/auth/confirm-email", new ConfirmEmailRequest(accountId, token));
        confirm.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Log in -> access token + HttpOnly refresh cookie
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, TaskMarketApiFactory.DefaultPassword));
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
        var setCookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AuthController.RefreshCookieName));
        setCookie.ShouldContain("httponly", Case.Insensitive);
        setCookie.ShouldContain("secure", Case.Insensitive);
        var firstRefreshCookie = setCookie.Split(';')[0];
        var firstAccess = (await login.Content.ReadFromJsonAsync<AccessTokenResponse>())!;

        // The access token is accepted by the API (account_valid = true)
        using (var authed = new HttpRequestMessage(HttpMethod.Get, "/api/contractor-profiles/me"))
        {
            authed.Headers.Authorization = new("Bearer", firstAccess.AccessToken);
            (await client.SendAsync(authed)).StatusCode.ShouldBe(HttpStatusCode.NotFound); // authenticated; no profile yet
        }

        // Refresh -> new access token, refresh cookie rotated
        var refresh = await client.PostAsync("/api/auth/refresh", null);
        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
        var refreshed = (await refresh.Content.ReadFromJsonAsync<AccessTokenResponse>())!;
        refreshed.AccessToken.ShouldNotBe(firstAccess.AccessToken);
        refresh.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AuthController.RefreshCookieName))
            .Split(';')[0].ShouldNotBe(firstRefreshCookie);

        // Reusing the rotated (old) refresh token is refused
        var noCookies = factory.CreateHttpsClient(handleCookies: false);
        using (var reuse = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh"))
        {
            reuse.Headers.Add("Cookie", firstRefreshCookie);
            (await noCookies.SendAsync(reuse)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        // Domain events reached the outbox and were processed
        var events = await factory.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.Content.Contains(accountId.ToString()))
            .Select(m => new { m.EventName, m.ProcessedOnUtc })
            .ToListAsync());
        events.Select(e => e.EventName).ShouldBe(
            ["AccountRegistered", "VerificationTokenSent", "UserConfirmed"], ignoreOrder: true);
        events.Where(e => e.EventName != "UserConfirmed").ShouldAllBe(e => e.ProcessedOnUtc != null);
    }

    [Fact]
    public async Task Confirm_with_expired_token_saves_VerificationTokenExpired_to_outbox_and_returns_error()
    {
        var client = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("late");
        await client.PostAsJsonAsync("/api/auth/register", TaskMarketApiFactory.Registration(email, TaskMarketApiFactory.DefaultPassword));
        await factory.DrainOutboxAsync();
        var (accountId, token) = factory.Emails.LastVerificationLink(email);

        // Given the verification token has expired (24h lifetime)
        factory.Clock.Advance(TimeSpan.FromHours(25));

        // When ConfirmUserAccount
        var confirm = await client.PostAsJsonAsync("/api/auth/confirm-email", new ConfirmEmailRequest(accountId, token));

        // Then the error is returned...
        confirm.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await confirm.Content.ReadAsStringAsync()).ShouldContain("UserAccount.VerificationTokenExpired");

        // ...and the aggregate was still saved, so VerificationTokenExpired is in the outbox
        var expiredEvents = await factory.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.EventName == "VerificationTokenExpired" && m.Content.Contains(accountId.ToString()))
            .CountAsync());
        expiredEvents.ShouldBe(1);
        var account = await factory.WithDbAsync(db => db.UserAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId));
        account.IsConfirmed.ShouldBeFalse();

        // The guest can resend (0.4) and confirm with the new token
        var resend = await client.PostAsJsonAsync("/api/auth/resend-verification", new ResendVerificationRequest(email));
        resend.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var (_, newToken) = factory.Emails.LastVerificationLink(email);
        var retry = await client.PostAsJsonAsync("/api/auth/confirm-email", new ConfirmEmailRequest(accountId, newToken));
        retry.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Confirm_with_wrong_token_returns_400_and_changes_nothing()
    {
        var client = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("wrong");
        await client.PostAsJsonAsync("/api/auth/register", TaskMarketApiFactory.Registration(email, TaskMarketApiFactory.DefaultPassword));
        await factory.DrainOutboxAsync();
        var (accountId, _) = factory.Emails.LastVerificationLink(email);

        var confirm = await client.PostAsJsonAsync("/api/auth/confirm-email", new ConfirmEmailRequest(accountId, "bm90LWEtdG9rZW4"));

        confirm.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await confirm.Content.ReadAsStringAsync()).ShouldContain("UserAccount.InvalidVerificationToken");
        var account = await factory.WithDbAsync(db => db.UserAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId));
        account.IsConfirmed.ShouldBeFalse();
    }

    [Fact]
    public async Task Confirm_twice_returns_409_and_resend_after_confirm_returns_409()
    {
        var client = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("twice");
        var accountId = await factory.RegisterAndConfirmAsync(client, email);
        var (_, token) = factory.Emails.LastVerificationLink(email);

        var again = await client.PostAsJsonAsync("/api/auth/confirm-email", new ConfirmEmailRequest(accountId, token));
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var resend = await client.PostAsJsonAsync("/api/auth/resend-verification", new ResendVerificationRequest(email));
        resend.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Register_with_invalid_input_returns_400_and_duplicate_email_returns_409()
    {
        var client = factory.CreateHttpsClient();

        var invalid = await client.PostAsJsonAsync("/api/auth/register", TaskMarketApiFactory.Registration("not-an-email", "short"));
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var email = TaskMarketApiFactory.NewEmail("dup");
        (await client.PostAsJsonAsync("/api/auth/register", TaskMarketApiFactory.Registration(email, TaskMarketApiFactory.DefaultPassword)))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
        (await client.PostAsJsonAsync("/api/auth/register", TaskMarketApiFactory.Registration(email.ToUpperInvariant(), TaskMarketApiFactory.DefaultPassword)))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Login_with_wrong_password_returns_401()
    {
        var client = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("badpwd");
        await factory.RegisterAndConfirmAsync(client, email);

        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "Wrong-Passw0rd!"));

        login.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_revokes_the_refresh_token()
    {
        var client = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("logout");
        await factory.RegisterAndConfirmAsync(client, email);
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, TaskMarketApiFactory.DefaultPassword));
        var refreshCookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AuthController.RefreshCookieName)).Split(';')[0];

        (await client.PostAsync("/api/auth/logout", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var noCookies = factory.CreateHttpsClient(handleCookies: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add("Cookie", refreshCookie);
        (await noCookies.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}

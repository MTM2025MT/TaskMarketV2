using System.Net.Http.Json;
using ErrorOr;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Identity.Commands;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Api.IntegrationTests.Policies;

/// <summary>
/// Policies and System commands are safe to run twice, and System commands do nothing when the state has moved on
/// (spec section 16).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class IdempotencyTests(TaskMarketApiFactory factory)
{
    [Fact]
    public async Task P1_running_twice_sends_one_verification_email()
    {
        var client = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("p1twice");
        var register = await client.PostAsJsonAsync("/api/auth/register", TaskMarketApiFactory.Registration(email, TaskMarketApiFactory.DefaultPassword));
        var accountId = (await register.Content.ReadFromJsonAsync<RegisterResponse>())!.UserAccountId;
        var evt = new AccountRegistered(accountId, 0, email);

        await RunPolicyAsync(evt);
        await RunPolicyAsync(evt);

        factory.Emails.SentTo(email).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Outbox_message_processed_again_does_not_rerun_handlers_that_already_succeeded()
    {
        var client = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("outbox");
        var register = await client.PostAsJsonAsync("/api/auth/register", TaskMarketApiFactory.Registration(email, TaskMarketApiFactory.DefaultPassword));
        var accountId = (await register.Content.ReadFromJsonAsync<RegisterResponse>())!.UserAccountId;
        await factory.DrainOutboxAsync();
        factory.Emails.SentTo(email).Count.ShouldBe(1);

        // Simulate a crash after the handler ran but before the message was marked processed.
        await factory.WithDbAsync(async db =>
        {
            var message = await db.OutboxMessages.SingleAsync(m => m.EventName == "AccountRegistered" && m.Content.Contains(accountId.ToString()));
            message.ProcessedOnUtc = null;
            return await db.SaveChangesAsync();
        });
        await factory.DrainOutboxAsync();

        factory.Emails.SentTo(email).Count.ShouldBe(1);
        var processed = await factory.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.EventName == "AccountRegistered" && m.Content.Contains(accountId.ToString()))
            .Select(m => m.ProcessedOnUtc)
            .SingleAsync());
        processed.ShouldNotBeNull();
    }

    [Fact]
    public async Task P2_running_twice_activates_once()
    {
        var profileId = await CreateVerifiedProfileAsync();
        var evt = new ContractorIdentityVerified(profileId, Guid.Empty);

        await RunPolicyAsync(evt);
        await RunPolicyAsync(evt);

        var (status, activatedEvents) = await factory.WithDbAsync(async db => (
            (await db.ContractorProfiles.AsNoTracking().SingleAsync(p => p.Id == profileId)).Status,
            await db.OutboxMessages.CountAsync(m => m.EventName == "ContractorActivated" && m.Content.Contains(profileId.ToString()))));
        status.ShouldBe(ContractorProfileStatus.Active);
        activatedEvents.ShouldBe(1);
    }

    [Fact]
    public async Task ActivateContractor_when_already_active_does_nothing()
    {
        var profileId = await CreateVerifiedProfileAsync();
        await factory.DrainOutboxAsync(); // P2 activates

        var result = await SendAsync(new ActivateContractor(profileId));

        result.IsError.ShouldBeFalse();
        var activatedEvents = await factory.WithDbAsync(db =>
            db.OutboxMessages.CountAsync(m => m.EventName == "ContractorActivated" && m.Content.Contains(profileId.ToString())));
        activatedEvents.ShouldBe(1);
    }

    [Fact]
    public async Task SendVerificationToken_when_account_already_confirmed_does_nothing()
    {
        var client = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("confirmed");
        var accountId = await factory.RegisterAndConfirmAsync(client, email);
        var emailsBefore = factory.Emails.SentTo(email).Count;

        var result = await SendAsync(new SendVerificationToken(accountId));

        result.IsError.ShouldBeFalse();
        factory.Emails.SentTo(email).Count.ShouldBe(emailsBefore);
    }

    private async Task<Guid> CreateVerifiedProfileAsync()
    {
        var contractor = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("idem");
        await factory.RegisterAndConfirmAsync(contractor, email);
        await factory.LoginAsync(contractor, email);
        var submit = await contractor.PostAsJsonAsync("/api/contractor-profiles", new SubmitContractorProfileRequest("Ida", "+1 555 0110", null, "Springfield", [1], TaskMarketApiFactory.TestDocuments));
        var profileId = (await submit.Content.ReadFromJsonAsync<SubmitContractorProfileResponse>())!.ContractorProfileId;

        var admin = factory.CreateHttpsClient();
        await factory.LoginAsync(admin, TaskMarketApiFactory.AdminEmail, TaskMarketApiFactory.AdminPassword);
        (await admin.PostAsync($"/api/admin/contractor-profiles/{profileId}/verify", null)).EnsureSuccessStatusCode();
        return profileId;
    }

    private Task<int> RunPolicyAsync<TEvent>(TEvent domainEvent)
        where TEvent : TaskMarket.Domain.Common.IDomainEvent =>
        factory.WithScopeAsync(async sp =>
        {
            foreach (var handler in sp.GetServices<IDomainEventHandler<TEvent>>())
            {
                await handler.Handle(domainEvent, CancellationToken.None);
            }

            return 0;
        });

    private Task<ErrorOr<Success>> SendAsync(ICommand<ErrorOr<Success>> command) =>
        factory.WithScopeAsync(async sp => await sp.GetRequiredService<ISender>().Send(command));
}

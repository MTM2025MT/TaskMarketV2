using System.Net;
using System.Net.Http.Json;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Communication.Abstractions;
using TaskMarket.Application.Communication.Commands;
using TaskMarket.Application.Communication.Queries;
using TaskMarket.Application.Identity.Queries;
using TaskMarket.Application.Marketplace.Queries;
using TaskMarket.Domain.Communication;
using TaskMarket.Infrastructure.Persistence;

namespace TaskMarket.Api.IntegrationTests.Marketplace;

/// <summary>Owner review of the Phase 2 field checklist (D-060 to D-064).</summary>
[Collection(ApiCollection.Name)]
public sealed class Phase2ReviewTests(TaskMarketApiFactory factory)
{
    private const int Plumbing = 1;
    private const int Painting = 4;
    private const int Gardening = 7;
    private const string CancelledSubject = "TaskMarket: A task was cancelled";

    // ---- D-060 The task takes the agreed date on hire

    [Fact]
    public async Task Hire_from_a_counter_offer_sets_the_task_date_to_the_agreed_date()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        var offerId = await SendOfferAsync(customer, taskId, profileId);
        var agreed = InDays(12);

        (await contractor.PostAsJsonAsync($"/api/direct-offers/{offerId}/counter", new CounterRequest(130m, agreed)))
            .EnsureSuccessStatusCode();
        (await customer.PostAsync($"/api/direct-offers/{offerId}/accept-counter", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        await AssertTaskAndContractDateAsync(taskId, agreed);
    }

    [Fact]
    public async Task Hire_from_a_bid_sets_the_task_date_to_the_agreed_date()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (contractor, _, _) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreatePublishedTaskAsync(customer, city);
        var agreed = InDays(15);
        var bidId = await SubmitBidAsync(contractor, taskId, agreed);

        (await customer.PostAsync($"/api/bids/{bidId}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        await AssertTaskAndContractDateAsync(taskId, agreed);
    }

    // ---- D-061 UpdateMyAccount

    [Fact]
    public async Task UpdateMyAccount_changes_what_contractors_see_in_offers_and_after_hire()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        var offerId = await SendOfferAsync(customer, taskId, profileId);

        (await customer.PutAsJsonAsync("/api/accounts/me", new UpdateMyAccountRequest(" Maya ", " Stone ", "+1 555 0777")))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var offers = await contractor.GetFromJsonAsync<PagedResult<NegotiationDto>>("/api/direct-offers/mine?pageSize=100");
        var offer = offers!.Items.Single(o => o.Id == offerId);
        offer.CustomerFirstName.ShouldBe("Maya");
        offer.CustomerLastName.ShouldBe("Stone");

        (await contractor.PostAsync($"/api/direct-offers/{offerId}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var task = await contractor.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}");
        task!.Private!.CustomerPhoneNumber.ShouldBe("+1 555 0777");

        var stored = await factory.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.EventName == "UserAccountUpdated" && m.Content.Contains(customerId.ToString()))
            .Select(m => m.Content).SingleAsync());
        stored.ShouldNotContain("0777"); // the event carries no personal data
    }

    [Fact]
    public async Task UpdateMyAccount_validates_input_and_needs_a_login()
    {
        var (customer, _) = await factory.CreateCustomerAsync();

        var invalid = await customer.PutAsJsonAsync("/api/accounts/me", new UpdateMyAccountRequest(" ", "", "not-a-phone"));
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var body = await invalid.Content.ReadAsStringAsync();
        body.ShouldContain("FirstName");
        body.ShouldContain("LastName");
        body.ShouldContain("PhoneNumber");

        (await factory.CreateHttpsClient().PutAsJsonAsync("/api/accounts/me", new UpdateMyAccountRequest("A", "B", "+1 555 0100")))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- D-062 Contractors are told when the task is cancelled

    [Fact]
    public async Task Cancelling_notifies_the_contractor_of_the_open_direct_offer_once()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (_, contractorId, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        await SendOfferAsync(customer, taskId, profileId);

        (await customer.PostAsync($"/api/tasks/{taskId}/cancel", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        await factory.DrainOutboxAsync();

        (await CancelledEmailsAsync(contractorId)).ShouldBe(1);
    }

    [Fact]
    public async Task Cancelling_notifies_only_contractors_whose_bid_was_still_open()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var (first, firstId, _) = await factory.CreateActiveContractorAsync(city, [Plumbing], "first");
        var (second, secondId, _) = await factory.CreateActiveContractorAsync(city, [Plumbing], "second");
        var (withdrawn, withdrawnId, _) = await factory.CreateActiveContractorAsync(city, [Plumbing], "withdrawn");
        var taskId = await CreatePublishedTaskAsync(customer, city);
        await SubmitBidAsync(first, taskId, InDays(7));
        await SubmitBidAsync(second, taskId, InDays(7));
        var withdrawnBid = await SubmitBidAsync(withdrawn, taskId, InDays(7));
        (await withdrawn.PostAsync($"/api/bids/{withdrawnBid}/withdraw", null)).EnsureSuccessStatusCode();

        (await customer.PostAsync($"/api/tasks/{taskId}/cancel", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        (await CancelledEmailsAsync(firstId)).ShouldBe(1);
        (await CancelledEmailsAsync(secondId)).ShouldBe(1);
        (await CancelledEmailsAsync(withdrawnId)).ShouldBe(0);
        (await CancelledEmailsAsync(customerId)).ShouldBe(0);
    }

    [Fact]
    public async Task Cancelling_a_draft_without_contractors_sends_nothing_and_the_event_is_processed()
    {
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var taskId = await CreateDraftAsync(customer, TaskMarketApiFactory.NewCity());

        (await customer.PostAsync($"/api/tasks/{taskId}/cancel", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        (await CancelledEmailsAsync(customerId)).ShouldBe(0);
        var processed = await factory.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.EventName == "TaskCancelledBeforeHire" && m.Content.Contains(taskId.ToString()))
            .Select(m => m.ProcessedOnUtc).SingleAsync());
        processed.ShouldNotBeNull();
    }

    // ---- D-063 ContractorSkills table

    [Fact]
    public async Task Skills_live_in_an_indexed_ContractorSkills_table_and_matching_queries_it()
    {
        var (jsonColumns, rowVersionColumns, indexes, sql) = await factory.WithDbAsync(async db =>
        {
            var json = await db.Database.SqlQuery<int>(
                $"SELECT COUNT(*) AS [Value] FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'ContractorProfiles' AND COLUMN_NAME = 'CategoryIds'").SingleAsync();
            var rowVersion = await db.Database.SqlQuery<int>(
                $"SELECT COUNT(*) AS [Value] FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'ChatChannels' AND COLUMN_NAME = 'RowVersion'").SingleAsync();
            var index = await db.Database.SqlQuery<int>(
                $"SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE name = 'IX_ContractorSkills_CategoryId_ContractorProfileId' AND object_id = OBJECT_ID('ContractorSkills')").SingleAsync();
            var query = db.ContractorProfiles.Where(p => p.Skills.Any(s => s.CategoryId == Plumbing)).ToQueryString();
            return (json, rowVersion, index, query);
        });

        jsonColumns.ShouldBe(0);
        rowVersionColumns.ShouldBe(0);
        indexes.ShouldBe(1);
        sql.ShouldContain("[ContractorSkills]");
        sql.ShouldNotContain("OPENJSON");
    }

    [Fact]
    public async Task Changing_skills_updates_the_rows_the_api_and_matching()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing, Painting]);
        var (customer, _) = await factory.CreateCustomerAsync();
        (await StoredSkillsAsync(profileId)).ShouldBe([Plumbing, Painting]);

        (await contractor.PutAsJsonAsync("/api/contractor-profiles/me",
                new UpdateContractorProfileRequest(city, [Painting, Gardening], null, "+1 555 0100")))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await StoredSkillsAsync(profileId)).ShouldBe([Painting, Gardening]);
        (await contractor.GetFromJsonAsync<ContractorProfileDto>("/api/contractor-profiles/me"))!
            .CategoryIds.ShouldBe([Painting, Gardening]);
        (await AvailableAsync(customer, Plumbing, city)).ShouldBeEmpty();
        (await AvailableAsync(customer, Gardening, city)).ShouldBe([profileId]);

        var plumbingTask = await CreatePublishedTaskAsync(customer, city, Plumbing);
        var gardeningTask = await CreatePublishedTaskAsync(customer, city, Gardening);
        (await MatchedEventAsync(plumbingTask)).ShouldNotContain(profileId.ToString());
        (await MatchedEventAsync(gardeningTask)).ShouldContain(profileId.ToString());
    }

    [Fact]
    public async Task Resubmitting_a_rejected_profile_replaces_its_skills()
    {
        var contractor = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("resubmit");
        await factory.RegisterAndConfirmAsync(contractor, email);
        await factory.LoginAsync(contractor, email);
        var profileId = await SubmitProfileAsync(contractor, [Plumbing, Painting]);
        var admin = await AdminAsync();
        (await admin.PostAsJsonAsync($"/api/admin/contractor-profiles/{profileId}/reject",
            new RejectContractorIdentityRequest("Unreadable"))).EnsureSuccessStatusCode();

        (await SubmitProfileAsync(contractor, [Painting, Gardening])).ShouldBe(profileId);

        (await StoredSkillsAsync(profileId)).ShouldBe([Painting, Gardening]);
    }

    [Fact]
    public async Task Profiles_awaiting_verification_are_listed_newest_first()
    {
        try
        {
            var older = await SubmitNewProfileAsync("older");
            factory.Clock.Advance(TimeSpan.FromMinutes(1));
            var newer = await SubmitNewProfileAsync("newer");

            var admin = await AdminAsync();
            var list = await admin.GetFromJsonAsync<PagedResult<ContractorProfileDto>>(
                "/api/admin/contractor-profiles/awaiting-verification?pageSize=100");

            list!.Items.Select(p => p.Id).Where(id => id == older || id == newer).ShouldBe([newer, older]);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    // ---- D-064 Chat never loads the whole conversation

    [Fact]
    public async Task SendMessage_and_MarkMessageAsRead_load_at_most_one_message()
    {
        var (customerId, contractorId, channelId) = await ChatWithMessagesAsync(5);
        var messageId = await factory.WithDbAsync(db => db.ChatMessages
            .Where(m => m.ChatChannelId == channelId).Select(m => m.Id).FirstAsync());

        await factory.WithScopeAsync(async sp =>
        {
            (await sp.GetRequiredService<ISender>().Send(new SendMessage(customerId, channelId, "One more"))).IsError.ShouldBeFalse();
            sp.GetRequiredService<AppDbContext>().ChangeTracker.Entries<ChatMessage>().Count().ShouldBe(1); // only the new one
            return 0;
        });

        await factory.WithScopeAsync(async sp =>
        {
            (await sp.GetRequiredService<ISender>().Send(new MarkMessageAsRead(contractorId, channelId, messageId)))
                .IsError.ShouldBeFalse();
            sp.GetRequiredService<AppDbContext>().ChangeTracker.Entries<ChatMessage>().Count().ShouldBe(1); // only the read one
            return 0;
        });

        (await factory.WithDbAsync(db => db.ChatMessages.CountAsync(m => m.ChatChannelId == channelId))).ShouldBe(6);
    }

    [Fact]
    public async Task A_message_of_another_chat_cannot_be_marked_read()
    {
        var (_, contractorId, channelId) = await ChatWithMessagesAsync(1);
        var (_, _, otherChannelId) = await ChatWithMessagesAsync(1);
        var otherMessageId = await factory.WithDbAsync(db => db.ChatMessages
            .Where(m => m.ChatChannelId == otherChannelId).Select(m => m.Id).SingleAsync());

        var result = await factory.WithScopeAsync(async sp =>
            await sp.GetRequiredService<ISender>().Send(new MarkMessageAsRead(contractorId, channelId, otherMessageId)));

        result.FirstError.Code.ShouldBe("ChatChannel.MessageNotFound");
    }

    [Fact]
    public async Task Two_people_sending_at_the_same_time_do_not_conflict()
    {
        var (customerId, contractorId, channelId) = await ChatWithMessagesAsync(0);
        using var first = factory.Services.CreateScope();
        using var second = factory.Services.CreateScope();
        var firstChannel = await first.ServiceProvider.GetRequiredService<IChatChannelRepository>()
            .GetByIdAsync(channelId, CancellationToken.None);
        var secondChannel = await second.ServiceProvider.GetRequiredService<IChatChannelRepository>()
            .GetByIdAsync(channelId, CancellationToken.None);

        firstChannel!.SendMessage(customerId, "From the customer", factory.Clock.UtcNow);
        secondChannel!.SendMessage(contractorId, "From the contractor", factory.Clock.UtcNow);
        await first.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
        await second.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();

        (await factory.WithDbAsync(db => db.ChatMessages.CountAsync(m => m.ChatChannelId == channelId))).ShouldBe(2);
    }

    [Fact]
    public async Task Chat_messages_are_paginated_newest_first()
    {
        try
        {
            var city = TaskMarketApiFactory.NewCity();
            var (customer, _) = await factory.CreateCustomerAsync();
            var (_, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
            await SendOfferAsync(customer, await CreateDraftAsync(customer, city), profileId);
            await factory.DrainOutboxAsync();
            var channelId = (await customer.GetFromJsonAsync<PagedResult<ChatChannelDto>>("/api/chats?pageSize=1"))!.Items.Single().Id;
            foreach (var text in new[] { "one", "two", "three" })
            {
                factory.Clock.Advance(TimeSpan.FromSeconds(1));
                (await customer.PostAsJsonAsync($"/api/chats/{channelId}/messages", new SendMessageRequest(text))).EnsureSuccessStatusCode();
            }

            var firstPage = await customer.GetFromJsonAsync<PagedResult<ChatMessageDto>>($"/api/chats/{channelId}/messages?page=1&pageSize=2");
            firstPage!.TotalCount.ShouldBe(3);
            firstPage.Items.Select(m => m.Text).ShouldBe(["three", "two"]);
            var secondPage = await customer.GetFromJsonAsync<PagedResult<ChatMessageDto>>($"/api/chats/{channelId}/messages?page=2&pageSize=2");
            secondPage!.Items.Select(m => m.Text).ShouldBe(["one"]);

            (await customer.GetAsync($"/api/chats/{channelId}/messages?pageSize={Paging.MaxPageSize + 1}"))
                .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    private DateTime InDays(int days) => factory.Clock.UtcNow.Date.AddDays(days).AddHours(9);

    private async Task AssertTaskAndContractDateAsync(Guid taskId, DateTime agreed)
    {
        var task = await factory.WithDbAsync(db => db.Tasks.SingleAsync(t => t.Id == taskId));
        var contract = await factory.WithDbAsync(db => db.JobContracts.SingleAsync(c => c.TaskId == taskId));
        contract.ScheduledDateUtc.ShouldBe(agreed);
        task.ScheduledDateUtc.ShouldBe(contract.ScheduledDateUtc);
    }

    private async Task<int> CancelledEmailsAsync(Guid accountId)
    {
        var email = await factory.WithDbAsync(db => db.UserAccounts.Where(a => a.Id == accountId).Select(a => a.Email).SingleAsync());
        return factory.Emails.SentTo(email).Count(m => m.Subject == CancelledSubject);
    }

    private Task<List<int>> StoredSkillsAsync(Guid profileId) =>
        factory.WithDbAsync(db => db.ContractorProfiles.Where(p => p.Id == profileId)
            .SelectMany(p => p.Skills).Select(s => s.CategoryId).OrderBy(id => id).ToListAsync());

    private static async Task<IReadOnlyList<Guid>> AvailableAsync(HttpClient customer, int categoryId, string city) =>
        (await customer.GetFromJsonAsync<PagedResult<ContractorSummaryDto>>($"/api/contractors?categoryId={categoryId}&city={city}"))!
        .Items.Select(c => c.ContractorProfileId).ToList();

    private Task<string> MatchedEventAsync(Guid taskId) =>
        factory.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.EventName == "TaskMatchedWithContractors" && m.Content.Contains(taskId.ToString()))
            .Select(m => m.Content).SingleAsync());

    private async Task<HttpClient> AdminAsync()
    {
        var admin = factory.CreateHttpsClient();
        await factory.LoginAsync(admin, TaskMarketApiFactory.AdminEmail, TaskMarketApiFactory.AdminPassword);
        return admin;
    }

    private async Task<Guid> SubmitNewProfileAsync(string prefix)
    {
        var contractor = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail(prefix);
        await factory.RegisterAndConfirmAsync(contractor, email);
        await factory.LoginAsync(contractor, email);
        return await SubmitProfileAsync(contractor, [Plumbing]);
    }

    private static async Task<Guid> SubmitProfileAsync(HttpClient contractor, int[] categoryIds)
    {
        var response = await contractor.PostAsJsonAsync("/api/contractor-profiles",
            new SubmitContractorProfileRequest("Rita", "+1 555 0100", null, "Springfield", categoryIds, TaskMarketApiFactory.TestDocuments));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SubmitContractorProfileResponse>())!.ContractorProfileId;
    }

    private async Task<(Guid CustomerId, Guid ContractorId, Guid ChannelId)> ChatWithMessagesAsync(int messages)
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var (_, contractorId, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        await SendOfferAsync(customer, taskId, profileId);
        await factory.DrainOutboxAsync();
        var channelId = await factory.WithDbAsync(db => db.ChatChannels.Where(c => c.TaskId == taskId).Select(c => c.Id).SingleAsync());
        for (var i = 0; i < messages; i++)
        {
            (await customer.PostAsJsonAsync($"/api/chats/{channelId}/messages", new SendMessageRequest($"Message {i}")))
                .EnsureSuccessStatusCode();
        }

        return (customerId, contractorId, channelId);
    }

    private async Task<Guid> CreateDraftAsync(HttpClient customer, string city, int categoryId = Plumbing)
    {
        var response = await customer.PostAsJsonAsync("/api/tasks",
            new TaskDraftRequest("Fix leaking tap", null, categoryId, city, "Main Street 1", "Block B", null, InDays(7), null, null));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CreateTaskDraftResponse>())!.TaskId;
    }

    private async Task<Guid> CreatePublishedTaskAsync(HttpClient customer, string city, int categoryId = Plumbing)
    {
        var taskId = await CreateDraftAsync(customer, city, categoryId);
        (await customer.PostAsync($"/api/tasks/{taskId}/publish", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        return taskId;
    }

    private async Task<Guid> SendOfferAsync(HttpClient customer, Guid taskId, Guid profileId)
    {
        var response = await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
            new SendDirectOfferRequest(profileId, 100m, InDays(7)));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<SendDirectOfferResponse>())!.DirectOfferId;
    }

    private static async Task<Guid> SubmitBidAsync(HttpClient contractor, Guid taskId, DateTime proposed)
    {
        var response = await contractor.PostAsJsonAsync($"/api/tasks/{taskId}/bids", new SubmitBidRequest(150m, proposed));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<SubmitBidResponse>())!.BidId;
    }
}

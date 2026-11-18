using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Communication.Queries;
using TaskMarket.Application.Identity.Queries;
using TaskMarket.Application.Marketplace.Queries;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Api.IntegrationTests.Marketplace;

/// <summary>Owner requests added to Phase 2 (D-051 to D-059).</summary>
[Collection(ApiCollection.Name)]
public sealed class Phase2AdditionsTests(TaskMarketApiFactory factory)
{
    private const int Plumbing = 1;

    // ---- D-051 CancelTaskBeforeHire

    [Fact]
    public async Task Cancelling_a_task_with_an_open_direct_offer_ends_the_offer()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        var offerId = await SendOfferAsync(customer, taskId, profileId);

        (await customer.PostAsync($"/api/tasks/{taskId}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await factory.DrainOutboxAsync(); // P9 runs for DirectOfferNegotiationEnded and must leave the task Cancelled

        var task = await GetTaskAsync(customer, taskId);
        task.Status.ShouldBe(nameof(TaskItemStatus.Cancelled));
        task.CancelledAtUtc.ShouldNotBeNull();
        (await factory.WithDbAsync(db => db.DirectOffers.SingleAsync(o => o.Id == offerId))).Status
            .ShouldBe(DirectOfferStatus.NegotiationEnded);
        (await contractor.PostAsync($"/api/direct-offers/{offerId}/accept", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await customer.PostAsync($"/api/tasks/{taskId}/publish", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await AssertEventStoredAsync(nameof(TaskCancelledBeforeHire), taskId);
    }

    [Fact]
    public async Task Cancelling_a_published_task_closes_its_open_bids_and_the_timer_does_nothing()
    {
        try
        {
            var city = TaskMarketApiFactory.NewCity();
            var (customer, _) = await factory.CreateCustomerAsync();
            var (first, _, _) = await factory.CreateActiveContractorAsync(city, [Plumbing], "first");
            var (second, _, _) = await factory.CreateActiveContractorAsync(city, [Plumbing], "second");
            var taskId = await CreatePublishedTaskAsync(customer, city);
            var firstBid = await SubmitBidAsync(first, taskId);
            var secondBid = await SubmitBidAsync(second, taskId);

            (await customer.PostAsync($"/api/tasks/{taskId}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

            var statuses = await factory.WithDbAsync(db =>
                db.Bids.Where(b => b.Id == firstBid || b.Id == secondBid).Select(b => b.Status).ToListAsync());
            statuses.ShouldAllBe(s => s == BidStatus.Rejected);

            factory.Clock.Advance(TimeSpan.FromDays(4));
            await factory.RunDueJobsAsync();
            await factory.DrainOutboxAsync();
            (await GetTaskAsync(customer, taskId)).Status.ShouldBe(nameof(TaskItemStatus.Cancelled));
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    [Fact]
    public async Task Cancel_is_refused_once_an_offer_is_accepted_or_the_task_is_assigned_and_for_other_customers()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (other, _) = await factory.CreateCustomerAsync("other");
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        var offerId = await SendOfferAsync(customer, taskId, profileId);

        (await other.PostAsync($"/api/tasks/{taskId}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await contractor.PostAsync($"/api/direct-offers/{offerId}/accept", null)).EnsureSuccessStatusCode();
        var pending = await customer.PostAsync($"/api/tasks/{taskId}/cancel", null); // accepted, hire not processed yet
        pending.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await pending.Content.ReadAsStringAsync()).ShouldContain("Task.AgreementPending");

        await factory.DrainOutboxAsync();
        var assigned = await customer.PostAsync($"/api/tasks/{taskId}/cancel", null);
        assigned.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await assigned.Content.ReadAsStringAsync()).ShouldContain("Task.CannotCancel");
    }

    // ---- D-055, D-053 Address and phone only for the owner and the hired contractor; D-052 names in offers, bids, chat

    [Fact]
    public async Task Address_and_phone_are_hidden_until_hire_and_then_shown_only_to_the_hired_contractor()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (hired, _, _) = await factory.CreateActiveContractorAsync(city, [Plumbing], "hired");
        var (loser, _, _) = await factory.CreateActiveContractorAsync(city, [Plumbing], "loser");
        var taskId = await CreatePublishedTaskAsync(customer, city);

        var own = await GetTaskAsync(customer, taskId);
        own.Private.ShouldNotBeNull();
        own.Private.Street.ShouldBe("Main Street 1");
        own.Private.CustomerPhoneNumber.ShouldBe("+1 555 0100");

        (await GetTaskAsync(hired, taskId)).Private.ShouldBeNull();
        var open = await hired.GetFromJsonAsync<PagedResult<TaskDto>>($"/api/tasks/open?city={city}");
        var listed = open!.Items.Single(t => t.Id == taskId);
        listed.Private.ShouldBeNull();
        listed.City.ShouldBe(city);
        listed.Budget.ShouldBe(200m); // D-056

        var winningBid = await SubmitBidAsync(hired, taskId);
        await SubmitBidAsync(loser, taskId);
        (await customer.PostAsync($"/api/bids/{winningBid}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        var afterHire = await GetTaskAsync(hired, taskId);
        afterHire.Private.ShouldNotBeNull();
        afterHire.Private.Street.ShouldBe("Main Street 1");
        afterHire.Private.Building.ShouldBe("Block B");
        afterHire.Private.AddressDetails.ShouldBe("Floor 2");
        afterHire.Private.CustomerFirstName.ShouldBe("Test");
        afterHire.Private.CustomerPhoneNumber.ShouldBe("+1 555 0100");
        (await GetTaskAsync(loser, taskId)).Private.ShouldBeNull();
    }

    [Fact]
    public async Task Customer_names_are_shown_to_the_contractor_in_offers_and_chat()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        await SendOfferAsync(customer, taskId, profileId);
        await factory.DrainOutboxAsync();

        var offers = await contractor.GetFromJsonAsync<PagedResult<NegotiationDto>>("/api/direct-offers/mine");
        var offer = offers!.Items.Single(o => o.TaskId == taskId);
        offer.CustomerFirstName.ShouldBe("Test");
        offer.CustomerLastName.ShouldBe("Customer");

        var chats = await contractor.GetFromJsonAsync<PagedResult<ChatChannelDto>>("/api/chats");
        var chat = chats!.Items.Single(c => c.TaskId == taskId);
        chat.CustomerFirstName.ShouldBe("Test");
        chat.CustomerLastName.ShouldBe("Customer");
    }

    [Fact]
    public async Task Registration_requires_names_and_phone_and_publishing_requires_the_full_address()
    {
        var client = factory.CreateHttpsClient();
        var missing = await client.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest(TaskMarketApiFactory.NewEmail("nameless"), TaskMarketApiFactory.DefaultPassword, " ", "", ""));
        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var body = await missing.Content.ReadAsStringAsync();
        body.ShouldContain("FirstName");
        body.ShouldContain("LastName");
        body.ShouldContain("PhoneNumber");

        var (customer, _) = await factory.CreateCustomerAsync();
        var noAddress = new TaskDraftRequest("Fix tap", null, Plumbing, TaskMarketApiFactory.NewCity(), null, null, null,
            factory.Clock.UtcNow.AddDays(7), null, null);
        var created = await customer.PostAsJsonAsync("/api/tasks", noAddress);
        var taskId = (await created.Content.ReadFromJsonAsync<CreateTaskDraftResponse>())!.TaskId;
        var publish = await customer.PostAsync($"/api/tasks/{taskId}/publish", null);
        publish.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await publish.Content.ReadAsStringAsync()).ShouldContain("Task.StreetRequired");

        (await customer.PostAsJsonAsync("/api/tasks", noAddress with { Budget = 0m })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---- D-059 Notes

    [Fact]
    public async Task Notes_are_kept_on_every_round_and_limited_to_500_characters()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);

        var tooLong = await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
            new SendDirectOfferRequest(profileId, 100m, InSevenDays(), new string('x', 501)));
        tooLong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var offerId = await SendOfferAsync(customer, taskId, profileId, "Please bring your own tools");
        (await contractor.PostAsJsonAsync($"/api/direct-offers/{offerId}/counter", new CounterRequest(140m, InSevenDays(), "Parts included")))
            .EnsureSuccessStatusCode();

        var offers = await customer.GetFromJsonAsync<PagedResult<NegotiationDto>>($"/api/tasks/{taskId}/offers-and-bids");
        var offer = offers!.Items.Single();
        offer.Note.ShouldBe("Parts included");
        offer.Rounds.Select(r => r.Note).ShouldBe(["Please bring your own tools", "Parts included"]);
    }

    // ---- D-054 Verification documents

    [Fact]
    public async Task Verification_documents_are_required_and_shown_to_the_admin()
    {
        var contractor = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("docs");
        await factory.RegisterAndConfirmAsync(contractor, email);
        await factory.LoginAsync(contractor, email);

        (await contractor.PostAsJsonAsync("/api/contractor-profiles",
                new SubmitContractorProfileRequest("Dora", "+1 555 0100", null, "Springfield", [Plumbing], [])))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await contractor.PostAsJsonAsync("/api/contractor-profiles",
                new SubmitContractorProfileRequest("Dora", "+1 555 0100", null, "Springfield", [Plumbing], ["not a url"])))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var submit = await contractor.PostAsJsonAsync("/api/contractor-profiles",
            new SubmitContractorProfileRequest("Dora", "+1 555 0100", null, "Springfield", [Plumbing],
                ["https://docs.example/id-front.jpg", "https://docs.example/id-back.jpg"]));
        submit.StatusCode.ShouldBe(HttpStatusCode.Created);
        var profileId = (await submit.Content.ReadFromJsonAsync<SubmitContractorProfileResponse>())!.ContractorProfileId;

        var admin = factory.CreateHttpsClient();
        await factory.LoginAsync(admin, TaskMarketApiFactory.AdminEmail, TaskMarketApiFactory.AdminPassword);
        var awaiting = await admin.GetFromJsonAsync<PagedResult<ContractorProfileDto>>(
            "/api/admin/contractor-profiles/awaiting-verification?pageSize=100");
        awaiting!.Items.Single(p => p.Id == profileId).VerificationDocumentUrls
            .ShouldBe(["https://docs.example/id-front.jpg", "https://docs.example/id-back.jpg"]);
    }

    // ---- D-057 UpdateContractorProfile

    [Fact]
    public async Task Active_contractor_updates_city_skills_bio_and_phone_without_reverification_and_is_matched_there()
    {
        var oldCity = TaskMarketApiFactory.NewCity();
        var newCity = TaskMarketApiFactory.NewCity();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(oldCity, [Plumbing]);
        var (customer, _) = await factory.CreateCustomerAsync();

        (await customer.PutAsJsonAsync("/api/contractor-profiles/me",
                new UpdateContractorProfileRequest(newCity, [Plumbing], null, "+1 555 0100")))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden); // Contractor role required
        (await contractor.PutAsJsonAsync("/api/contractor-profiles/me",
                new UpdateContractorProfileRequest(newCity, [999], null, "+1 555 0100")))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest); // unknown category
        (await contractor.PutAsJsonAsync("/api/contractor-profiles/me",
                new UpdateContractorProfileRequest(newCity, [Plumbing, 4], "Now also painting", "+1 555 0777")))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var mine = await contractor.GetFromJsonAsync<ContractorProfileDto>("/api/contractor-profiles/me");
        mine!.Status.ShouldBe("Active");
        mine.City.ShouldBe(newCity);
        mine.CategoryIds.ShouldBe([Plumbing, 4]);
        mine.Bio.ShouldBe("Now also painting");
        mine.PhoneNumber.ShouldBe("+1 555 0777");
        mine.UpdatedAtUtc.ShouldBeGreaterThan(mine.CreatedAtUtc);

        var taskId = await CreatePublishedTaskAsync(customer, newCity);
        var matched = await factory.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.EventName == nameof(TaskMatchedWithContractors) && m.Content.Contains(taskId.ToString()))
            .Select(m => m.Content).SingleAsync());
        matched.ShouldContain(profileId.ToString());
    }

    // ---- D-058 CreatedAtUtc / UpdatedAtUtc, newest first

    [Fact]
    public async Task Lists_are_sorted_newest_first_and_UpdatedAtUtc_follows_changes()
    {
        try
        {
            var city = TaskMarketApiFactory.NewCity();
            var (customer, _) = await factory.CreateCustomerAsync();
            var first = await CreateDraftAsync(customer, city);
            factory.Clock.Advance(TimeSpan.FromMinutes(1));
            var second = await CreateDraftAsync(customer, city);
            factory.Clock.Advance(TimeSpan.FromMinutes(1));
            var third = await CreateDraftAsync(customer, city);

            var mine = await customer.GetFromJsonAsync<PagedResult<TaskDto>>("/api/tasks/mine?pageSize=100");
            mine!.Items.Select(t => t.Id).Take(3).ShouldBe([third, second, first]);

            var before = await GetTaskAsync(customer, first);
            factory.Clock.Advance(TimeSpan.FromMinutes(1));
            (await customer.PostAsync($"/api/tasks/{first}/publish", null)).EnsureSuccessStatusCode();
            var after = await GetTaskAsync(customer, first);
            after.CreatedAtUtc.ShouldBe(before.CreatedAtUtc);
            after.UpdatedAtUtc.ShouldBeGreaterThan(before.UpdatedAtUtc);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    private DateTime InSevenDays() => factory.Clock.UtcNow.AddDays(7);

    private async Task<Guid> CreateDraftAsync(HttpClient customer, string city)
    {
        var response = await customer.PostAsJsonAsync("/api/tasks",
            new TaskDraftRequest("Fix leaking tap", null, Plumbing, city, "Main Street 1", "Block B", "Floor 2", InSevenDays(), 200m, null));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CreateTaskDraftResponse>())!.TaskId;
    }

    private async Task<Guid> CreatePublishedTaskAsync(HttpClient customer, string city)
    {
        var taskId = await CreateDraftAsync(customer, city);
        (await customer.PostAsync($"/api/tasks/{taskId}/publish", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        return taskId;
    }

    private async Task<Guid> SendOfferAsync(HttpClient customer, Guid taskId, Guid profileId, string? note = null)
    {
        var response = await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
            new SendDirectOfferRequest(profileId, 100m, InSevenDays(), note));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<SendDirectOfferResponse>())!.DirectOfferId;
    }

    private async Task<Guid> SubmitBidAsync(HttpClient contractor, Guid taskId)
    {
        var response = await contractor.PostAsJsonAsync($"/api/tasks/{taskId}/bids", new SubmitBidRequest(150m, InSevenDays()));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<SubmitBidResponse>())!.BidId;
    }

    private static async Task<TaskDto> GetTaskAsync(HttpClient client, Guid taskId) =>
        (await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}"))!;

    private Task AssertEventStoredAsync(string eventName, Guid taskId) =>
        factory.WithDbAsync(async db =>
        {
            var message = await db.OutboxMessages
                .Where(m => m.EventName == eventName && m.Content.Contains(taskId.ToString()))
                .SingleOrDefaultAsync();
            message.ShouldNotBeNull($"{eventName} for task {taskId} was not stored");
            message.ProcessedOnUtc.ShouldNotBeNull();
            return 0;
        });
}

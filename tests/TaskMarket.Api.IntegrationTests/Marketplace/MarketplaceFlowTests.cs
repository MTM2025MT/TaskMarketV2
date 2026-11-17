using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Communication.Queries;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Application.Marketplace.Queries;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Api.IntegrationTests.Marketplace;

/// <summary>
/// Phase 2 "Done when": both branches reach ContractorHired, timers expire offers and close bidding, and an unhired
/// task returns to draft.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class MarketplaceFlowTests(TaskMarketApiFactory factory)
{
    private const int Plumbing = 1;
    private const int Painting = 4;

    // Branch A: direct offer -> counter -> accept counter -> ContractorHired
    [Fact]
    public async Task Branch_A_direct_offer_with_counter_reaches_ContractorHired()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var (contractor, contractorId, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);

        // 1.2 SendDirectOffer (+ D-035 task reserved)
        var send = await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
            new SendDirectOfferRequest(profileId, 100m, InSevenDays()));
        send.StatusCode.ShouldBe(HttpStatusCode.Created);
        var offerId = (await send.Content.ReadFromJsonAsync<SendDirectOfferResponse>())!.DirectOfferId;
        (await GetTaskAsync(customer, taskId)).Status.ShouldBe(nameof(TaskItemStatus.OfferPending));

        // P3 opens the chat, P4 schedules the expiry, the contractor is notified
        await factory.DrainOutboxAsync();
        (await ChannelsOfAsync(customer)).ShouldContain(c => c.TaskId == taskId && c.ContractorProfileId == profileId);
        factory.Jobs.Scheduled.ShouldContain(j => j.Command.Equals(new ExpireDirectOffer(offerId)));
        factory.Emails.Sent.ShouldContain(m => m.Subject.Contains("direct offer"));

        // 1.6 contractor counters, 1.7 customer accepts the counter
        (await contractor.PostAsJsonAsync($"/api/direct-offers/{offerId}/counter", new CounterRequest(150m, InSevenDays())))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await contractor.PostAsync($"/api/direct-offers/{offerId}/accept-counter", null))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict); // only the side that did not send the last offer
        (await customer.PostAsync($"/api/direct-offers/{offerId}/accept-counter", null))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // P7 -> 1.21 HireContractor
        await factory.DrainOutboxAsync();
        var contract = await factory.WithDbAsync(db => db.JobContracts.SingleAsync(c => c.TaskId == taskId));
        contract.Price.ShouldBe(150m);
        contract.CustomerAccountId.ShouldBe(customerId);
        contract.ContractorAccountId.ShouldBe(contractorId);
        contract.Source.ShouldBe(HireSource.DirectOffer);
        contract.Status.ShouldBe(JobContractStatus.AwaitingPayment);
        await AssertEventStoredAsync(nameof(ContractorHired), taskId);

        var task = await GetTaskAsync(customer, taskId);
        task.Status.ShouldBe(nameof(TaskItemStatus.Assigned));
        task.JobContractId.ShouldBe(contract.Id);
    }

    [Fact]
    public async Task Branch_A_contractor_accepts_the_original_offer_and_is_hired()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        var offerId = await SendOfferAsync(customer, taskId, profileId, 120m);

        (await customer.PostAsync($"/api/direct-offers/{offerId}/accept", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await contractor.PostAsync($"/api/direct-offers/{offerId}/accept", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await factory.DrainOutboxAsync();

        (await factory.WithDbAsync(db => db.JobContracts.SingleAsync(c => c.TaskId == taskId))).Price.ShouldBe(120m);
        (await GetTaskAsync(customer, taskId)).Status.ShouldBe(nameof(TaskItemStatus.Assigned));
    }

    // Branch B: publish -> match -> bids -> counter-bid -> accept counter -> ContractorHired, other bids rejected
    [Fact]
    public async Task Branch_B_public_bidding_reaches_ContractorHired_and_rejects_other_bids()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (first, _, firstProfile) = await factory.CreateActiveContractorAsync(city, [Plumbing], "first");
        var (second, _, secondProfile) = await factory.CreateActiveContractorAsync(city, [Plumbing, Painting], "second");
        var (_, _, painterProfile) = await factory.CreateActiveContractorAsync(city, [Painting], "painter");
        var (_, _, elsewhereProfile) = await factory.CreateActiveContractorAsync(TaskMarketApiFactory.NewCity(), [Plumbing], "elsewhere");
        var taskId = await CreateDraftAsync(customer, city);

        // 1.10 PublishTask -> P5 MatchContractors (1.11), P6 schedules CloseBidding
        (await customer.PostAsync($"/api/tasks/{taskId}/publish", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await factory.DrainOutboxAsync();
        var matched = await factory.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.EventName == nameof(TaskMatchedWithContractors) && m.Content.Contains(taskId.ToString()))
            .Select(m => m.Content).SingleAsync());
        matched.ShouldContain(firstProfile.ToString());
        matched.ShouldContain(secondProfile.ToString());
        matched.ShouldNotContain(painterProfile.ToString());
        matched.ShouldNotContain(elsewhereProfile.ToString());
        factory.Jobs.Scheduled.ShouldContain(j => j.Command.Equals(new CloseBidding(taskId, 1)));

        // Contractors see the open task
        var open = await first.GetFromJsonAsync<PagedResult<TaskDto>>($"/api/tasks/open?categoryId={Plumbing}&city={city}");
        open!.Items.ShouldContain(t => t.Id == taskId);

        // 1.12 SubmitBid x2; P3 opens two chats
        var firstBid = await SubmitBidAsync(first, taskId, 200m);
        var secondBid = await SubmitBidAsync(second, taskId, 180m);
        (await first.PostAsJsonAsync($"/api/tasks/{taskId}/bids", new SubmitBidRequest(190m, InSevenDays())))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict); // D-038: one open bid per contractor
        await factory.DrainOutboxAsync();
        (await ChannelsOfAsync(customer)).Count(c => c.TaskId == taskId).ShouldBe(2);

        var offersAndBids = await customer.GetFromJsonAsync<PagedResult<NegotiationDto>>($"/api/tasks/{taskId}/offers-and-bids");
        offersAndBids!.Items.Select(n => n.Id).ShouldBe([firstBid, secondBid], ignoreOrder: true);

        // 1.14 customer counters the second bid, 1.15 the contractor accepts the counter
        (await customer.PostAsJsonAsync($"/api/bids/{secondBid}/counter", new CounterRequest(160m, InSevenDays())))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await second.PostAsync($"/api/bids/{secondBid}/accept-counter", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // P7 hires, P8 rejects the other bid and closes bidding
        await factory.DrainOutboxAsync();
        var contract = await factory.WithDbAsync(db => db.JobContracts.SingleAsync(c => c.TaskId == taskId));
        contract.Price.ShouldBe(160m);
        contract.ContractorProfileId.ShouldBe(secondProfile);
        contract.Source.ShouldBe(HireSource.Bid);
        (await factory.WithDbAsync(db => db.Bids.SingleAsync(b => b.Id == firstBid))).Status.ShouldBe(BidStatus.Rejected);
        (await GetTaskAsync(customer, taskId)).Status.ShouldBe(nameof(TaskItemStatus.Assigned));

        // Accepting is refused once a contractor is hired
        (await first.PostAsJsonAsync($"/api/bids/{firstBid}/counter", new CounterRequest(150m, InSevenDays())))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Branch_B_customer_accepts_a_bid_as_is()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (contractor, _, _) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreatePublishedTaskAsync(customer, city);
        var bidId = await SubmitBidAsync(contractor, taskId, 210m);

        (await contractor.PostAsync($"/api/bids/{bidId}/accept", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await customer.PostAsync($"/api/bids/{bidId}/accept", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await factory.DrainOutboxAsync();

        (await factory.WithDbAsync(db => db.JobContracts.SingleAsync(c => c.TaskId == taskId))).Price.ShouldBe(210m);
        (await GetTaskAsync(customer, taskId)).Status.ShouldBe(nameof(TaskItemStatus.Assigned));
    }

    // Timer: P4 expires a direct offer with no response; P9 returns the task to draft.
    [Fact]
    public async Task Unanswered_direct_offer_expires_and_task_returns_to_draft()
    {
        try
        {
            var city = TaskMarketApiFactory.NewCity();
            var (customer, _) = await factory.CreateCustomerAsync();
            var (_, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
            var taskId = await CreateDraftAsync(customer, city);
            var offerId = await SendOfferAsync(customer, taskId, profileId, 100m);
            await factory.DrainOutboxAsync();

            factory.Clock.Advance(TimeSpan.FromHours(25));
            var results = await factory.RunDueJobsAsync();
            results.ShouldContain(r => r.Command.Equals(new ExpireDirectOffer(offerId)) && !r.Result.IsError);
            await factory.DrainOutboxAsync();

            (await factory.WithDbAsync(db => db.DirectOffers.SingleAsync(o => o.Id == offerId))).Status
                .ShouldBe(DirectOfferStatus.Expired);
            (await GetTaskAsync(customer, taskId)).Status.ShouldBe(nameof(TaskItemStatus.Draft));
            await AssertEventStoredAsync(nameof(TaskReturnedToDraft), taskId);

            // The draft can be published again
            (await customer.PostAsync($"/api/tasks/{taskId}/publish", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    // Timer: state moved on -> ExpireDirectOffer does nothing.
    [Fact]
    public async Task Expiry_timer_does_nothing_once_the_contractor_responded()
    {
        try
        {
            var city = TaskMarketApiFactory.NewCity();
            var (customer, _) = await factory.CreateCustomerAsync();
            var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
            var taskId = await CreateDraftAsync(customer, city);
            var offerId = await SendOfferAsync(customer, taskId, profileId, 100m);
            await factory.DrainOutboxAsync();
            (await contractor.PostAsJsonAsync($"/api/direct-offers/{offerId}/counter", new CounterRequest(130m, InSevenDays())))
                .EnsureSuccessStatusCode();

            factory.Clock.Advance(TimeSpan.FromHours(25));
            var results = await factory.RunDueJobsAsync();
            results.ShouldContain(r => r.Command.Equals(new ExpireDirectOffer(offerId)) && !r.Result.IsError);
            await factory.DrainOutboxAsync();

            (await factory.WithDbAsync(db => db.DirectOffers.SingleAsync(o => o.Id == offerId))).Status
                .ShouldBe(DirectOfferStatus.Countered);
            (await GetTaskAsync(customer, taskId)).Status.ShouldBe(nameof(TaskItemStatus.OfferPending));
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    // P9 on DirectOfferDeclined and DirectOfferNegotiationEnded
    [Theory]
    [InlineData("decline")]
    [InlineData("end-negotiation")]
    public async Task Declined_or_ended_direct_offer_returns_task_to_draft(string action)
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        var offerId = await SendOfferAsync(customer, taskId, profileId, 100m);

        (await contractor.PostAsync($"/api/direct-offers/{offerId}/{action}", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await factory.DrainOutboxAsync();

        (await GetTaskAsync(customer, taskId)).Status.ShouldBe(nameof(TaskItemStatus.Draft));
    }

    // Timer: P6 closes bidding when the window ends; with no hire P9 returns the task to draft.
    [Fact]
    public async Task Bidding_window_ends_without_hire_and_task_returns_to_draft()
    {
        try
        {
            var city = TaskMarketApiFactory.NewCity();
            var (customer, _) = await factory.CreateCustomerAsync();
            var (contractor, _, _) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
            var taskId = await CreatePublishedTaskAsync(customer, city);
            var bidId = await SubmitBidAsync(contractor, taskId, 200m);

            // Before the window ends the timer does nothing
            factory.Clock.Advance(TimeSpan.FromDays(1));
            await factory.RunDueJobsAsync();
            (await GetTaskAsync(customer, taskId)).Status.ShouldBe(nameof(TaskItemStatus.Published));

            factory.Clock.Advance(TimeSpan.FromDays(2) + TimeSpan.FromMinutes(1));
            var results = await factory.RunDueJobsAsync();
            results.ShouldContain(r => r.Command.Equals(new CloseBidding(taskId, 1)) && !r.Result.IsError);
            await factory.DrainOutboxAsync();

            await AssertEventStoredAsync(nameof(BiddingClosed), taskId);
            (await GetTaskAsync(customer, taskId)).Status.ShouldBe(nameof(TaskItemStatus.Draft));

            // D-038: the old bid cannot be acted on any more
            (await customer.PostAsync($"/api/bids/{bidId}/accept", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    // Chat (rows 1.24, 1.25)
    [Fact]
    public async Task Participants_chat_and_mark_messages_read_outsiders_cannot()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var (outsider, _) = await factory.CreateCustomerAsync("outsider");
        var taskId = await CreateDraftAsync(customer, city);
        await SendOfferAsync(customer, taskId, profileId, 100m);
        await factory.DrainOutboxAsync();
        var channel = (await ChannelsOfAsync(contractor)).Single(c => c.TaskId == taskId);

        var sent = await contractor.PostAsJsonAsync($"/api/chats/{channel.Id}/messages", new SendMessageRequest("When can I come?"));
        sent.StatusCode.ShouldBe(HttpStatusCode.Created);
        var messageId = (await sent.Content.ReadFromJsonAsync<SendMessageResponse>())!.MessageId;

        (await ChannelsOfAsync(customer)).Single(c => c.Id == channel.Id).UnreadCount.ShouldBe(1);
        var messages = await customer.GetFromJsonAsync<PagedResult<ChatMessageDto>>($"/api/chats/{channel.Id}/messages");
        messages!.Items.ShouldHaveSingleItem().Text.ShouldBe("When can I come?");

        (await contractor.PostAsync($"/api/chats/{channel.Id}/messages/{messageId}/read", null))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict); // only the recipient
        (await customer.PostAsync($"/api/chats/{channel.Id}/messages/{messageId}/read", null))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ChannelsOfAsync(customer)).Single(c => c.Id == channel.Id).UnreadCount.ShouldBe(0);

        (await outsider.GetAsync($"/api/chats/{channel.Id}/messages")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await outsider.PostAsJsonAsync($"/api/chats/{channel.Id}/messages", new SendMessageRequest("hi")))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // Ownership, roles and validation
    [Fact]
    public async Task Only_the_owner_can_change_a_task_and_only_contractors_can_bid()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (other, _) = await factory.CreateCustomerAsync("other");
        var taskId = await CreateDraftAsync(customer, city);

        (await other.PostAsync($"/api/tasks/{taskId}/publish", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await other.GetAsync($"/api/tasks/{taskId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await customer.PostAsync($"/api/tasks/{taskId}/publish", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await other.PostAsJsonAsync($"/api/tasks/{taskId}/bids", new SubmitBidRequest(100m, InSevenDays())))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden); // no Contractor role
        (await customer.PutAsJsonAsync($"/api/tasks/{taskId}", DraftRequest(city)))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict); // no longer a draft
    }

    [Fact]
    public async Task Draft_can_be_updated_and_publishing_needs_category_city_and_future_date()
    {
        var (customer, _) = await factory.CreateCustomerAsync();
        var create = await customer.PostAsJsonAsync("/api/tasks", new TaskDraftRequest("Paint fence", null, null, null, null, null, null, null, null, null));
        create.StatusCode.ShouldBe(HttpStatusCode.Created);
        var taskId = (await create.Content.ReadFromJsonAsync<CreateTaskDraftResponse>())!.TaskId;

        var publish = await customer.PostAsync($"/api/tasks/{taskId}/publish", null);
        publish.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await publish.Content.ReadAsStringAsync()).ShouldContain("Task.CategoryRequired");

        (await customer.PutAsJsonAsync($"/api/tasks/{taskId}", DraftRequest(TaskMarketApiFactory.NewCity()) with { CategoryId = 999 }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await customer.PutAsJsonAsync($"/api/tasks/{taskId}", DraftRequest(TaskMarketApiFactory.NewCity())))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await customer.PostAsync($"/api/tasks/{taskId}/publish", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Contractor_cannot_get_an_offer_for_their_own_task_and_offers_need_an_available_contractor()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (contractor, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var ownTask = await CreateDraftAsync(contractor, city);

        var self = await contractor.PostAsJsonAsync($"/api/tasks/{ownTask}/direct-offers",
            new SendDirectOfferRequest(profileId, 100m, InSevenDays()));
        self.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await self.Content.ReadAsStringAsync()).ShouldContain("Negotiation.CannotDealWithOwnTask");

        var (customer, _) = await factory.CreateCustomerAsync();
        var taskId = await CreateDraftAsync(customer, city);
        (await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
                new SendDirectOfferRequest(Guid.NewGuid(), 100m, InSevenDays())))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
                new SendDirectOfferRequest(profileId, 0m, factory.Clock.UtcNow.AddDays(-1))))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Customer_finds_available_contractors_by_category_and_city()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (_, _, plumber) = await factory.CreateActiveContractorAsync(city, [Plumbing], "plumber");
        var (_, _, painter) = await factory.CreateActiveContractorAsync(city, [Painting], "painter");

        var found = await customer.GetFromJsonAsync<PagedResult<ContractorSummaryDto>>(
            $"/api/contractors?categoryId={Plumbing}&city={city.ToUpperInvariant()}");
        found!.Items.Select(c => c.ContractorProfileId).ShouldBe([plumber]);

        var profile = await customer.GetFromJsonAsync<ContractorPublicProfileDto>($"/api/contractors/{painter}");
        profile!.IsAvailable.ShouldBeTrue();
        profile.Rating.ShouldBeNull();

        (await customer.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Count.ShouldBeGreaterThanOrEqualTo(10);
    }

    private DateTime InSevenDays() => factory.Clock.UtcNow.AddDays(7);

    private TaskDraftRequest DraftRequest(string city) =>
        new("Fix leaking tap", "Kitchen tap drips", Plumbing, city, "Main Street 1", "Block B", "Floor 2", InSevenDays(), 200m,
            ["https://img.example/tap.jpg"]);

    private async Task<Guid> CreateDraftAsync(HttpClient customer, string city)
    {
        var response = await customer.PostAsJsonAsync("/api/tasks", DraftRequest(city));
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

    private async Task<Guid> SendOfferAsync(HttpClient customer, Guid taskId, Guid profileId, decimal price)
    {
        var response = await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
            new SendDirectOfferRequest(profileId, price, InSevenDays()));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<SendDirectOfferResponse>())!.DirectOfferId;
    }

    private async Task<Guid> SubmitBidAsync(HttpClient contractor, Guid taskId, decimal price)
    {
        var response = await contractor.PostAsJsonAsync($"/api/tasks/{taskId}/bids", new SubmitBidRequest(price, InSevenDays()));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<SubmitBidResponse>())!.BidId;
    }

    private static async Task<TaskDto> GetTaskAsync(HttpClient client, Guid taskId) =>
        (await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}"))!;

    private static async Task<IReadOnlyList<ChatChannelDto>> ChannelsOfAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<PagedResult<ChatChannelDto>>("/api/chats?pageSize=100"))!.Items;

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

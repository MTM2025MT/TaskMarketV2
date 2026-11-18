using System.Net.Http.Json;
using ErrorOr;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Communication.Commands;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Api.IntegrationTests.Marketplace;

/// <summary>Phase 2 System commands are safe to run twice, and do nothing once the state has moved on (spec section 16, D-041).</summary>
[Collection(ApiCollection.Name)]
public sealed class SystemCommandIdempotencyTests(TaskMarketApiFactory factory)
{
    private const int Plumbing = 1;

    [Fact]
    public async Task HireContractor_twice_creates_one_contract()
    {
        var (taskId, offerId, customerId, contractorId, profileId) = await AcceptedDirectOfferAsync();
        var command = new HireContractor(taskId, customerId, profileId, contractorId, 100m, factory.Clock.UtcNow.AddDays(7),
            HireSource.DirectOffer, offerId);

        (await SendAsync(command)).IsError.ShouldBeFalse();
        (await SendAsync(command)).IsError.ShouldBeFalse();

        (await factory.WithDbAsync(db => db.JobContracts.CountAsync(c => c.TaskId == taskId))).ShouldBe(1);
        (await CountEventsAsync(nameof(ContractorHired), taskId)).ShouldBe(1);
    }

    [Fact]
    public async Task OpenChatChannel_twice_reuses_the_channel()
    {
        var (taskId, _, customerId, contractorId, profileId) = await AcceptedDirectOfferAsync();
        var command = new OpenChatChannel(taskId, customerId, profileId, contractorId);

        (await SendAsync(command)).IsError.ShouldBeFalse();
        (await SendAsync(command)).IsError.ShouldBeFalse();

        (await factory.WithDbAsync(db => db.ChatChannels.CountAsync(c => c.TaskId == taskId))).ShouldBe(1);
    }

    [Fact]
    public async Task MatchContractors_and_RejectOtherBids_twice_raise_their_events_once()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (first, _, _) = await factory.CreateActiveContractorAsync(city, [Plumbing], "first");
        var (second, _, _) = await factory.CreateActiveContractorAsync(city, [Plumbing], "second");
        var taskId = await CreateDraftAsync(customer, city);
        (await customer.PostAsync($"/api/tasks/{taskId}/publish", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        (await SendAsync(new MatchContractors(taskId, 1))).IsError.ShouldBeFalse();
        (await CountEventsAsync(nameof(TaskMatchedWithContractors), taskId)).ShouldBe(1);

        var firstBid = await SubmitBidAsync(first, taskId);
        var secondBid = await SubmitBidAsync(second, taskId);
        (await customer.PostAsync($"/api/bids/{secondBid}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        (await SendAsync(new RejectOtherBids(taskId, secondBid))).IsError.ShouldBeFalse();
        (await SendAsync(new CloseBidding(taskId, 1))).IsError.ShouldBeFalse();

        (await CountEventsAsync(nameof(BidRejected), taskId)).ShouldBe(1);
        (await factory.WithDbAsync(db => db.Bids.SingleAsync(b => b.Id == firstBid))).Status.ShouldBe(BidStatus.Rejected);
        (await factory.WithDbAsync(db => db.Bids.SingleAsync(b => b.Id == secondBid))).Status.ShouldBe(BidStatus.Accepted);
        (await CountEventsAsync(nameof(BiddingClosed), taskId)).ShouldBeLessThanOrEqualTo(1);
    }

    [Fact]
    public async Task Stale_ReturnTaskToDraft_and_CloseBidding_do_nothing()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, _) = await factory.CreateCustomerAsync();
        var (_, _, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        var offerId = await SendOfferAsync(customer, taskId, profileId);

        // A ReturnTaskToDraft for another (old) offer, or for a bidding round, leaves the open offer alone.
        (await SendAsync(new ReturnTaskToDraft(taskId, Guid.NewGuid(), null))).IsError.ShouldBeFalse();
        (await SendAsync(new ReturnTaskToDraft(taskId, null, 1))).IsError.ShouldBeFalse();
        (await SendAsync(new CloseBidding(taskId, 1))).IsError.ShouldBeFalse();

        var task = await factory.WithDbAsync(db => db.Tasks.SingleAsync(t => t.Id == taskId));
        task.Status.ShouldBe(TaskItemStatus.OfferPending);
        task.CurrentDirectOfferId.ShouldBe(offerId);
    }

    private async Task<(Guid TaskId, Guid OfferId, Guid CustomerId, Guid ContractorId, Guid ProfileId)> AcceptedDirectOfferAsync()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var (contractor, contractorId, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        var offerId = await SendOfferAsync(customer, taskId, profileId);
        (await contractor.PostAsync($"/api/direct-offers/{offerId}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // P3 opened the chat, P7 hired
        return (taskId, offerId, customerId, contractorId, profileId);
    }

    private async Task<Guid> CreateDraftAsync(HttpClient customer, string city)
    {
        var response = await customer.PostAsJsonAsync("/api/tasks",
            new TaskDraftRequest("Fix tap", null, Plumbing, city, "Main Street 1", "1", null, factory.Clock.UtcNow.AddDays(7), null, null));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreateTaskDraftResponse>())!.TaskId;
    }

    private async Task<Guid> SendOfferAsync(HttpClient customer, Guid taskId, Guid profileId)
    {
        var response = await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
            new SendDirectOfferRequest(profileId, 100m, factory.Clock.UtcNow.AddDays(7)));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SendDirectOfferResponse>())!.DirectOfferId;
    }

    private async Task<Guid> SubmitBidAsync(HttpClient contractor, Guid taskId)
    {
        var response = await contractor.PostAsJsonAsync($"/api/tasks/{taskId}/bids",
            new SubmitBidRequest(150m, factory.Clock.UtcNow.AddDays(7)));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SubmitBidResponse>())!.BidId;
    }

    private Task<int> CountEventsAsync(string eventName, Guid taskId) =>
        factory.WithDbAsync(db => db.OutboxMessages.CountAsync(m => m.EventName == eventName && m.Content.Contains(taskId.ToString())));

    private Task<ErrorOr<Success>> SendAsync(ICommand<ErrorOr<Success>> command) =>
        factory.WithScopeAsync(async sp => await sp.GetRequiredService<ISender>().Send(command));
}

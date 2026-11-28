using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ErrorOr;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaskMarket.Api.Controllers;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Marketplace;
using TaskMarket.Infrastructure.Payments;

namespace TaskMarket.Api.IntegrationTests.Infrastructure;

/// <summary>A hired contract with both parties logged in.</summary>
public sealed record TestHire(
    HttpClient Customer, Guid CustomerId, HttpClient Contractor, Guid ContractorId, Guid ProfileId, Guid TaskId, Guid ContractId);

/// <summary>Shared steps for the Phase 4 flow tests: hire, pay, work, and reading the rows they change.</summary>
public sealed class ContractScenarios(TaskMarketApiFactory factory)
{
    public const int Plumbing = 1;
    public const decimal Price = 100m;
    public const string AdminAlertSubject = "TaskMarket: Payment needs attention";

    public MarketplaceOptions Marketplace => factory.Services.GetRequiredService<IOptions<MarketplaceOptions>>().Value;

    /// <summary>Direct offer → accepted → P7 hires. The job is <paramref name="scheduledIn"/> from now (default 7 days).</summary>
    public async Task<TestHire> HireAsync(decimal price = Price, TimeSpan? scheduledIn = null)
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var (contractor, contractorId, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var scheduled = factory.Clock.UtcNow + (scheduledIn ?? TimeSpan.FromDays(7));
        var draft = await customer.PostAsJsonAsync("/api/tasks",
            new TaskDraftRequest("Fix tap", null, Plumbing, city, "Main Street 1", "1", null, scheduled, null, null));
        draft.EnsureSuccessStatusCode();
        var taskId = (await draft.Content.ReadFromJsonAsync<CreateTaskDraftResponse>())!.TaskId;
        var offer = await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
            new SendDirectOfferRequest(profileId, price, scheduled));
        offer.EnsureSuccessStatusCode();
        var offerId = (await offer.Content.ReadFromJsonAsync<SendDirectOfferResponse>())!.DirectOfferId;
        (await contractor.PostAsync($"/api/direct-offers/{offerId}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var contractId = await factory.WithDbAsync(db => db.JobContracts.Where(c => c.SourceId == offerId).Select(c => c.Id).SingleAsync());
        return new TestHire(customer, customerId, contractor, contractorId, profileId, taskId, contractId);
    }

    /// <summary>Authorize → P11 capture → MarkContractFunded (→ P12 timers).</summary>
    public async Task FundAsync(TestHire hire)
    {
        (await hire.Customer.PostAsJsonAsync($"/api/job-contracts/{hire.ContractId}/authorize-payment",
            new AuthorizePaymentMethodRequest("fake-token"))).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);
    }

    public async Task<TestHire> FundedHireAsync(decimal price = Price, TimeSpan? scheduledIn = null)
    {
        var hire = await HireAsync(price, scheduledIn);
        await FundAsync(hire);
        return hire;
    }

    public Task<HttpResponseMessage> PostAsync(HttpClient client, TestHire hire, string action) =>
        client.PostAsync($"/api/job-contracts/{hire.ContractId}/{action}", null);

    public Task<JobContract> ContractAsync(TestHire hire) =>
        factory.WithDbAsync(db => db.JobContracts.AsNoTracking().SingleAsync(c => c.Id == hire.ContractId));

    public Task<EscrowPayment> PaymentAsync(TestHire hire) =>
        factory.WithDbAsync(db => db.EscrowPayments.AsNoTracking().SingleAsync(p => p.JobContractId == hire.ContractId));

    public Task<Payout?> PayoutAsync(TestHire hire) =>
        factory.WithDbAsync(db => db.Payouts.AsNoTracking().SingleOrDefaultAsync(p => p.JobContractId == hire.ContractId));

    public Task<TaskItem> TaskAsync(TestHire hire) =>
        factory.WithDbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == hire.TaskId));

    public Task<string> EmailOfAsync(Guid accountId) =>
        factory.WithDbAsync(db => db.UserAccounts.Where(a => a.Id == accountId).Select(a => a.Email).SingleAsync());

    public async Task<List<string>> SubjectsToAsync(Guid accountId) =>
        factory.Emails.SentTo(await EmailOfAsync(accountId)).Select(m => m.Subject).ToList();

    public Task<int> CountEventsAsync(string eventName, Guid id) =>
        factory.WithDbAsync(db => db.OutboxMessages.CountAsync(m => m.EventName == eventName && m.Content.Contains(id.ToString())));

    public Task<ErrorOr<Success>> SendAsync(ICommand<ErrorOr<Success>> command) =>
        factory.WithScopeAsync(async sp => await sp.GetRequiredService<ISender>().Send(command));

    /// <summary>Money the fake actually moved for this escrow, as (operation, amount), in order.</summary>
    public List<(string Operation, decimal Amount)> MoneyMoved(EscrowPayment payment) =>
        factory.PaymentGateway.Applied.Where(c => c.IdempotencyKey.StartsWith($"{payment.Id}:", StringComparison.Ordinal))
            .Select(c => (c.Operation, c.Amount)).ToList();

    public List<EmailMessage> AdminAlertsAbout(Guid contractId) =>
        factory.Emails.SentTo(TaskMarketApiFactory.AdminEmail)
            .Where(m => m.Subject == AdminAlertSubject && m.TextBody.Contains($"contract {contractId}", StringComparison.Ordinal))
            .ToList();

    public async Task<HttpClient> AdminAsync()
    {
        var admin = factory.CreateHttpsClient();
        await factory.LoginAsync(admin, TaskMarketApiFactory.AdminEmail, TaskMarketApiFactory.AdminPassword);
        return admin;
    }

    /// <summary>Drains the outbox and runs due timers until nothing more happens (a few rounds of policies and jobs).</summary>
    public async Task SettleAsync()
    {
        for (var round = 0; round < 5; round++)
        {
            var processed = await factory.DrainOutboxAsync();
            var ran = await factory.RunDueJobsAsync();
            if (processed == 0 && ran.Count == 0)
            {
                return;
            }
        }
    }

    public void UseGateway(FakePaymentOutcome refund = FakePaymentOutcome.Succeed, FakePaymentOutcome payout = FakePaymentOutcome.Succeed) =>
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions { RefundOutcome = refund, PayoutOutcome = payout };

    public static async Task ShouldBeProblemAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        response.StatusCode.ShouldBe(status);
        if (code is not null)
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            problem.GetProperty("code").GetString().ShouldBe(code);
        }
    }

    public static Task ShouldBeRefusedAsync(HttpResponseMessage response, string code) =>
        ShouldBeProblemAsync(response, HttpStatusCode.Conflict, code);

    public async Task RepostAndPublishAgainAsync(TestHire hire)
    {
        (await hire.Customer.PostAsync($"/api/tasks/{hire.TaskId}/repost", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Draft);
        var task = await TaskAsync(hire);
        (await hire.Customer.PutAsJsonAsync($"/api/tasks/{hire.TaskId}", new TaskDraftRequest(task.Title, task.Description,
            task.CategoryId, task.City, task.Street, task.Building, task.AddressDetails, factory.Clock.UtcNow.AddDays(5), null, null)))
            .EnsureSuccessStatusCode();
        (await hire.Customer.PostAsync($"/api/tasks/{hire.TaskId}/publish", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Published);
    }

    /// <summary>Sends a System command and checks it reports success.</summary>
    public async Task SendOkAsync(ICommand<ErrorOr<Success>> command) => (await SendAsync(command)).IsError.ShouldBeFalse();

    public Task<ErrorOr<int>> ReconcileAsync() =>
        factory.WithScopeAsync(async sp => await sp.GetRequiredService<ISender>().Send(new ReconcileEscrowFunding()));

    public static RefundEscrowInFull FullRefundFor(TestHire hire) => RefundEscrowInFull.ForEndedContract(hire.ContractId);

    public static CloseTask CloseTaskFor(TestHire hire) => new(hire.TaskId, hire.ContractId);
}

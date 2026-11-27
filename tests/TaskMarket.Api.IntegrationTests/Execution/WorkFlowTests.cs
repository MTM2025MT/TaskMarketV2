using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ErrorOr;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Execution.Queries;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Application.Marketplace.Queries;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Marketplace;
using TaskMarket.Infrastructure.Payments;
using TaskMarket.Infrastructure.Persistence;

namespace TaskMarket.Api.IntegrationTests.Execution;

/// <summary>
/// Phase 3b end to end with the real FakePaymentGateway: rows 2.13 to 2.17 and 2.24 to 2.27, policies P16, P19, P20,
/// MarkTaskCompleted (D-107), and every "thing to look at" of docs/PHASE-3B-REVIEW.md.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed partial class WorkFlowTests(TaskMarketApiFactory factory) : IDisposable
{
    private const int Plumbing = 1;
    private const decimal Price = 100m;
    private const string AdminAlertSubject = "TaskMarket: Payment needs attention";
    private static readonly TimeSpan AutoApproveAfter = TimeSpan.FromHours(48);
    private static readonly TimeSpan PastRetryDelay = TimeSpan.FromMinutes(2);

    public void Dispose()
    {
        factory.Clock.Reset();
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions();
        factory.TestGateway.NextPayoutResults.Clear();
    }

    // ---- Spec section 13 "done": draft -> hire -> pay -> start -> complete -> approve -> release -> payout -> reviews

    [Fact]
    public async Task Done_a_task_goes_from_draft_to_both_reviews_with_no_database_edits()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var (contractor, contractorId, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);

        // Draft -> direct offer -> accepted -> P7 hires
        var taskId = await CreateDraftAsync(customer, city);
        var offerId = await SendOfferAsync(customer, taskId, profileId, Price);
        (await contractor.PostAsync($"/api/direct-offers/{offerId}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var contractId = (await customer.GetFromJsonAsync<PagedContracts>("/api/job-contracts/mine"))!.Items
            .Single(c => c.TaskId == taskId).Id;

        // Pay -> P11 captures -> MarkContractFunded
        (await customer.PostAsJsonAsync($"/api/job-contracts/{contractId}/authorize-payment",
            new AuthorizePaymentMethodRequest("fake-token"))).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        (await GetContractAsync(contractor, contractId)).Status.ShouldBe(nameof(JobContractStatus.Funded));

        // 2.13 -> 2.14 -> 2.15
        (await contractor.PostAsync($"/api/job-contracts/{contractId}/start-work", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await contractor.PostAsync($"/api/job-contracts/{contractId}/complete-work", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await customer.PostAsync($"/api/job-contracts/{contractId}/approve-work", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // P19 releases, P20 pays out, the task is Completed (D-107)
        await factory.DrainOutboxAsync();

        // 2.26 and 2.27
        var reviewOfContractor = await customer.PostAsJsonAsync(
            $"/api/job-contracts/{contractId}/review-contractor", new ReviewRequest(5, "Quick and clean"));
        reviewOfContractor.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await contractor.PostAsJsonAsync($"/api/job-contracts/{contractId}/review-customer", new ReviewRequest(4, null)))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        await factory.DrainOutboxAsync();

        var forContractor = await GetContractAsync(contractor, contractId);
        forContractor.Status.ShouldBe(nameof(JobContractStatus.WorkApproved));
        forContractor.ApprovedAutomatically.ShouldBeFalse();
        forContractor.Escrow!.Status.ShouldBe(nameof(EscrowPaymentStatus.Released));
        forContractor.Payout.ShouldNotBeNull();
        forContractor.Payout.Status.ShouldBe(nameof(PayoutStatus.PaidOut));
        forContractor.Payout.PlatformFee.ShouldBe(10m);
        forContractor.Payout.NetAmount.ShouldBe(90m);
        forContractor.Reviews!.Select(r => (r.Side, r.Rating)).ShouldBe(
            [(nameof(ReviewSide.CustomerReviewsContractor), 5), (nameof(ReviewSide.ContractorReviewsCustomer), 4)],
            ignoreOrder: true);

        var forCustomer = await GetContractAsync(customer, contractId);
        forCustomer.Payout.ShouldBeNull(); // the fee is the contractor's business (D-108)
        forCustomer.Escrow!.Status.ShouldBe(nameof(EscrowPaymentStatus.Released));

        var task = (await customer.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}"))!;
        task.Status.ShouldBe(nameof(TaskItemStatus.Completed));

        var profile = (await customer.GetFromJsonAsync<ContractorPublicProfileDto>($"/api/contractors/{profileId}"))!;
        profile.Rating.ShouldBe(5m);
        profile.ReviewCount.ShouldBe(1);
        profile.PastJobs.ShouldHaveSingleItem().TaskId.ShouldBe(taskId);
        var listed = (await customer.GetFromJsonAsync<PagedContractors>($"/api/contractors?city={city}"))!.Items;
        listed.ShouldHaveSingleItem().Rating.ShouldBe(5m);

        // Money moved exactly once each way.
        var escrowId = await factory.WithDbAsync(db => db.EscrowPayments.Where(p => p.JobContractId == contractId).Select(p => p.Id).SingleAsync());
        factory.PaymentGateway.Applied.Where(c => c.IdempotencyKey.StartsWith($"{escrowId}:", StringComparison.Ordinal))
            .Select(c => (c.Operation, c.Amount)).ShouldBe(
            [
                (FakePaymentGateway.AuthorizeOperation, Price),
                (FakePaymentGateway.CaptureOperation, Price),
                (FakePaymentGateway.PayoutOperation, 90m),
            ]);

        // Each side was told (D-106).
        var customerEmail = await EmailOfAsync(customerId);
        var contractorEmail = await EmailOfAsync(contractorId);
        factory.Emails.SentTo(customerEmail).ShouldContain(m => m.Subject == "TaskMarket: Work started");
        factory.Emails.SentTo(customerEmail).ShouldContain(m => m.Subject == "TaskMarket: Work completed, please check it");
        factory.Emails.SentTo(contractorEmail).ShouldContain(m => m.Subject == "TaskMarket: Work approved");
        factory.Emails.SentTo(contractorEmail).ShouldContain(m => m.Subject == "TaskMarket: You have been paid"
                                                                 && m.TextBody.Contains("90.00", StringComparison.Ordinal));
    }

    // ---- 2.13 to 2.15: who may act, and in which state

    [Fact]
    public async Task Work_commands_are_only_for_the_right_party_and_state()
    {
        var hire = await HireByDirectOfferAsync();
        var other = await HireByDirectOfferAsync();

        // Not funded yet
        await ShouldBeProblemAsync(await StartAsync(hire), HttpStatusCode.Conflict, "JobContract.NotFunded");
        await FundAsync(hire);

        // Another contract's contractor, or the customer (no Contractor role)
        await ShouldBeProblemAsync(await StartAsync(hire, other.Contractor), HttpStatusCode.Forbidden, "JobContract.NotContractor");
        (await StartAsync(hire, hire.Customer)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await ShouldBeProblemAsync(await CompleteAsync(hire), HttpStatusCode.Conflict, "JobContract.WorkNotStarted");

        (await StartAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeProblemAsync(await StartAsync(hire), HttpStatusCode.Conflict, "JobContract.WorkAlreadyStarted");
        await ShouldBeProblemAsync(await ApproveAsync(hire), HttpStatusCode.Conflict, "JobContract.WorkNotCompleted");

        (await CompleteAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeProblemAsync(await ApproveAsync(hire, other.Customer), HttpStatusCode.Forbidden, "JobContract.NotCustomer");
        await ShouldBeProblemAsync(await RevisionAsync(hire, other.Customer), HttpStatusCode.Forbidden, "JobContract.NotCustomer");
        (await ApproveAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeProblemAsync(await ApproveAsync(hire), HttpStatusCode.Conflict, "JobContract.WorkNotCompleted");

        (await hire.Customer.PostAsync($"/api/job-contracts/{Guid.NewGuid()}/approve-work", null)).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);
        (await CountEventsAsync(nameof(WorkStarted), hire.ContractId)).ShouldBe(1);
        (await CountEventsAsync(nameof(WorkApproved), hire.ContractId)).ShouldBe(1);
    }

    // ---- A. Auto-approve timer fires after the customer already approved

    [Fact]
    public async Task A_Auto_approve_timer_after_the_customer_approved_does_nothing()
    {
        var hire = await StartedHireAsync();
        var completedAt = factory.Clock.UtcNow;
        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // P16 schedules the timer

        var timer = factory.Jobs.Scheduled.Where(j => j.Command is AutoApproveWork a && a.JobContractId == hire.ContractId)
            .ShouldHaveSingleItem();
        timer.RunAtUtc.ShouldBe((await ContractAsync(hire)).AutoApproveAtUtc!.Value);
        timer.RunAtUtc.ShouldBeInRange(completedAt + AutoApproveAfter, factory.Clock.UtcNow + AutoApproveAfter);

        (await ApproveAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        factory.Clock.Advance(AutoApproveAfter + TimeSpan.FromMinutes(1));
        var ran = await factory.RunDueJobsAsync();
        ran.ShouldContain(r => r.Command.Equals(new AutoApproveWork(hire.ContractId)) && !r.Result.IsError);
        await factory.DrainOutboxAsync();

        var contract = await ContractAsync(hire);
        contract.ApprovedAutomatically.ShouldBeFalse();
        (await CountEventsAsync(nameof(WorkApproved), hire.ContractId)).ShouldBe(1);
        (await CountEventsAsync(nameof(WorkAutoApproved), hire.ContractId)).ShouldBe(0);
        (await CountEventsAsync(nameof(EscrowReleased), hire.ContractId)).ShouldBe(1); // release ran once
        (await PayoutAsync(hire)).Status.ShouldBe(PayoutStatus.PaidOut);
    }

    // A: approve and timer at the very same moment: the rowversion lets only one of them save.
    [Fact]
    public async Task A_Customer_approval_and_timer_at_the_same_moment_only_one_wins()
    {
        var hire = await StartedHireAsync();
        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        factory.Clock.Advance(AutoApproveAfter + TimeSpan.FromMinutes(1));

        using var customerScope = factory.Services.CreateScope();
        using var timerScope = factory.Services.CreateScope();
        var customerDb = customerScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var timerDb = timerScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var byCustomer = await customerDb.JobContracts.SingleAsync(c => c.Id == hire.ContractId);
        var byTimer = await timerDb.JobContracts.SingleAsync(c => c.Id == hire.ContractId);

        byCustomer.ApproveWork(factory.Clock.UtcNow).IsError.ShouldBeFalse();
        byTimer.AutoApproveWork(factory.Clock.UtcNow).IsError.ShouldBeFalse();
        await customerDb.SaveChangesAsync();
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => timerDb.SaveChangesAsync());

        // Hangfire retries the timer job: it now sees WorkApproved and does nothing.
        (await SendAsync(new AutoApproveWork(hire.ContractId))).IsError.ShouldBeFalse();
        (await CountEventsAsync(nameof(WorkApproved), hire.ContractId)).ShouldBe(1);
        (await CountEventsAsync(nameof(WorkAutoApproved), hire.ContractId)).ShouldBe(0);
        (await ContractAsync(hire)).ApprovedAutomatically.ShouldBeFalse();
    }

    // 2.16 / P16: no answer from the customer -> approved automatically, then released, paid out and completed.
    [Fact]
    public async Task A_Silent_customer_work_is_auto_approved_released_and_paid_out()
    {
        var hire = await StartedHireAsync();
        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        factory.Clock.Advance(AutoApproveAfter - TimeSpan.FromMinutes(1));
        await factory.RunDueJobsAsync(); // not due yet
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.WorkCompleted);

        factory.Clock.Advance(TimeSpan.FromMinutes(2));
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync();

        var contract = await ContractAsync(hire);
        contract.Status.ShouldBe(JobContractStatus.WorkApproved);
        contract.ApprovedAutomatically.ShouldBeTrue();
        (await CountEventsAsync(nameof(WorkAutoApproved), hire.ContractId)).ShouldBe(1);
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Released);
        (await PayoutAsync(hire)).Status.ShouldBe(PayoutStatus.PaidOut);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Completed);
        factory.Emails.SentTo(await EmailOfAsync(hire.ContractorId))
            .ShouldContain(m => m.TextBody.Contains("approved automatically", StringComparison.Ordinal));
    }

    // ---- B. Old timer after a revision

    [Fact]
    public async Task B_Timer_of_the_first_completion_does_not_approve_the_second_completion_early()
    {
        var hire = await StartedHireAsync();
        (await CompleteAsync(hire)).EnsureSuccessStatusCode(); // timer 1 at t0 + 48 h
        await factory.DrainOutboxAsync();
        (await RevisionAsync(hire)).EnsureSuccessStatusCode();
        factory.Clock.Advance(TimeSpan.FromHours(24));
        (await CompleteAsync(hire)).EnsureSuccessStatusCode(); // timer 2 at t0 + 72 h
        await factory.DrainOutboxAsync();
        factory.Jobs.Scheduled.Count(j => j.Command is AutoApproveWork a && a.JobContractId == hire.ContractId).ShouldBe(2);

        factory.Clock.Advance(TimeSpan.FromHours(25)); // past timer 1 only
        var ran = await factory.RunDueJobsAsync();
        ran.Count(r => r.Command.Equals(new AutoApproveWork(hire.ContractId))).ShouldBe(1);

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.WorkCompleted);
        (await CountEventsAsync(nameof(WorkAutoApproved), hire.ContractId)).ShouldBe(0);

        factory.Clock.Advance(TimeSpan.FromHours(24)); // past timer 2
        await factory.RunDueJobsAsync();

        var contract = await ContractAsync(hire);
        contract.Status.ShouldBe(JobContractStatus.WorkApproved);
        contract.ApprovedAutomatically.ShouldBeTrue();
        (await CountEventsAsync(nameof(WorkAutoApproved), hire.ContractId)).ShouldBe(1);
    }

    // ---- C. Revision limit

    [Fact]
    public async Task C_After_MaxRevisions_the_customer_can_only_approve()
    {
        var hire = await StartedHireAsync();
        for (var i = 1; i <= 3; i++)
        {
            (await CompleteAsync(hire)).EnsureSuccessStatusCode();
            (await RevisionAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            (await ContractAsync(hire)).RevisionCount.ShouldBe(i);
        }

        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        await ShouldBeProblemAsync(await RevisionAsync(hire), HttpStatusCode.Conflict, "JobContract.RevisionLimitReached");
        await ShouldBeProblemAsync(await RevisionAsync(hire, hire.Contractor), HttpStatusCode.Forbidden, null);

        var contract = await ContractAsync(hire);
        contract.Status.ShouldBe(JobContractStatus.WorkCompleted);
        contract.RevisionCount.ShouldBe(3);
        (await CountEventsAsync(nameof(RevisionRequested), hire.ContractId)).ShouldBe(3);

        (await ApproveAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await factory.DrainOutboxAsync();
        factory.Emails.SentTo(await EmailOfAsync(hire.ContractorId)).Count(m => m.Subject == "TaskMarket: Revision requested")
            .ShouldBe(3);
    }

    // ---- I. Late copy of "funded" after work started

    [Fact]
    public async Task I_MarkContractFunded_after_work_started_does_nothing_and_alerts_nobody()
    {
        var hire = await StartedHireAsync();
        var escrow = await PaymentAsync(hire);
        var alertsBefore = AdminAlertsAbout(hire.ContractId).Count;

        (await SendAsync(new MarkContractFunded(hire.ContractId, escrow.Id))).IsError.ShouldBeFalse();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.WorkStarted);
        AdminAlertsAbout(hire.ContractId).Count.ShouldBe(alertsBefore);
        (await CountEventsAsync(nameof(ContractMarkedFunded), hire.ContractId)).ShouldBe(1);
    }

    // ---- K. Task marked Completed (D-107)

    [Fact]
    public async Task K_Approved_work_completes_the_task_once_and_the_task_is_then_closed()
    {
        var hire = await ApprovedHireAsync();

        var task = await TaskAsync(hire);
        task.Status.ShouldBe(TaskItemStatus.Completed);
        task.CompletedAtUtc.ShouldNotBeNull();
        (await CountEventsAsync(nameof(TaskCompleted), hire.TaskId)).ShouldBe(1);

        (await SendAsync(new MarkTaskCompleted(hire.TaskId, hire.ContractId))).IsError.ShouldBeFalse(); // sent twice
        (await SendAsync(new MarkTaskCompleted(hire.TaskId, Guid.NewGuid()))).IsError.ShouldBeFalse(); // another contract
        (await CountEventsAsync(nameof(TaskCompleted), hire.TaskId)).ShouldBe(1);
        (await TaskAsync(hire)).CompletedAtUtc.ShouldBe(task.CompletedAtUtc);

        await ShouldBeProblemAsync(await hire.Customer.PostAsync($"/api/tasks/{hire.TaskId}/publish", null),
            HttpStatusCode.Conflict, "Task.NotDraft");
        await ShouldBeProblemAsync(await hire.Customer.PostAsync($"/api/tasks/{hire.TaskId}/cancel", null),
            HttpStatusCode.Conflict, "Task.CannotCancel");

        // The hired contractor still sees the private details of the finished task.
        var forContractor = (await hire.Contractor.GetFromJsonAsync<TaskDto>($"/api/tasks/{hire.TaskId}"))!;
        forContractor.Private.ShouldNotBeNull();
    }

    [Fact]
    public async Task K_A_task_whose_work_is_not_approved_stays_Assigned()
    {
        var hire = await StartedHireAsync();

        (await SendAsync(new MarkTaskCompleted(hire.TaskId, hire.ContractId))).IsError.ShouldBeFalse();

        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Assigned);
        (await CountEventsAsync(nameof(TaskCompleted), hire.TaskId)).ShouldBe(0);
    }

    // ---- Helpers

    private sealed record Hire(
        HttpClient Customer, Guid CustomerId, HttpClient Contractor, Guid ContractorId, Guid ProfileId, Guid TaskId, Guid ContractId);

    private sealed record PagedContracts(List<JobContractDto> Items);

    private sealed record PagedContractors(List<ContractorSummaryDto> Items);

    private void UseGateway(FakePaymentOutcome payout = FakePaymentOutcome.Succeed) =>
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions { PayoutOutcome = payout };

    private async Task<Hire> HireByDirectOfferAsync(decimal price = Price)
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var (contractor, contractorId, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        var offerId = await SendOfferAsync(customer, taskId, profileId, price);
        (await contractor.PostAsync($"/api/direct-offers/{offerId}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // P7 hires
        var contractId = await factory.WithDbAsync(db => db.JobContracts.Where(c => c.SourceId == offerId).Select(c => c.Id).SingleAsync());
        return new Hire(customer, customerId, contractor, contractorId, profileId, taskId, contractId);
    }

    private async Task FundAsync(Hire hire)
    {
        (await hire.Customer.PostAsJsonAsync($"/api/job-contracts/{hire.ContractId}/authorize-payment",
            new AuthorizePaymentMethodRequest("fake-token"))).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // P11 capture, MarkContractFunded
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);
    }

    private async Task<Hire> StartedHireAsync(decimal price = Price)
    {
        var hire = await HireByDirectOfferAsync(price);
        await FundAsync(hire);
        (await StartAsync(hire)).EnsureSuccessStatusCode();
        return hire;
    }

    /// <summary>Approved by the customer; the outbox is drained, so the escrow is released and the payout ran.</summary>
    private async Task<Hire> ApprovedHireAsync(decimal price = Price)
    {
        var hire = await StartedHireAsync(price);
        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        (await ApproveAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        return hire;
    }

    private async Task<Guid> CreateDraftAsync(HttpClient customer, string city)
    {
        var response = await customer.PostAsJsonAsync("/api/tasks",
            new TaskDraftRequest("Fix tap", null, Plumbing, city, "Main Street 1", "1", null, factory.Clock.UtcNow.AddDays(7), null, null));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreateTaskDraftResponse>())!.TaskId;
    }

    private async Task<Guid> SendOfferAsync(HttpClient customer, Guid taskId, Guid profileId, decimal price)
    {
        var response = await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
            new SendDirectOfferRequest(profileId, price, factory.Clock.UtcNow.AddDays(7)));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SendDirectOfferResponse>())!.DirectOfferId;
    }

    private Task<HttpResponseMessage> StartAsync(Hire hire, HttpClient? client = null) =>
        (client ?? hire.Contractor).PostAsync($"/api/job-contracts/{hire.ContractId}/start-work", null);

    private Task<HttpResponseMessage> CompleteAsync(Hire hire, HttpClient? client = null) =>
        (client ?? hire.Contractor).PostAsync($"/api/job-contracts/{hire.ContractId}/complete-work", null);

    private Task<HttpResponseMessage> ApproveAsync(Hire hire, HttpClient? client = null) =>
        (client ?? hire.Customer).PostAsync($"/api/job-contracts/{hire.ContractId}/approve-work", null);

    private Task<HttpResponseMessage> RevisionAsync(Hire hire, HttpClient? client = null) =>
        (client ?? hire.Customer).PostAsync($"/api/job-contracts/{hire.ContractId}/request-revision", null);

    private Task<HttpResponseMessage> ReviewContractorAsync(Hire hire, int rating = 5, HttpClient? client = null) =>
        (client ?? hire.Customer).PostAsJsonAsync(
            $"/api/job-contracts/{hire.ContractId}/review-contractor", new ReviewRequest(rating, null));

    private Task<HttpResponseMessage> ReviewCustomerAsync(Hire hire, int rating = 5, HttpClient? client = null) =>
        (client ?? hire.Contractor).PostAsJsonAsync(
            $"/api/job-contracts/{hire.ContractId}/review-customer", new ReviewRequest(rating, null));

    private static async Task<JobContractDto> GetContractAsync(HttpClient client, Guid contractId) =>
        (await client.GetFromJsonAsync<JobContractDto>($"/api/job-contracts/{contractId}"))!;

    private Task<JobContract> ContractAsync(Hire hire) =>
        factory.WithDbAsync(db => db.JobContracts.AsNoTracking().SingleAsync(c => c.Id == hire.ContractId));

    private Task<EscrowPayment> PaymentAsync(Hire hire) =>
        factory.WithDbAsync(db => db.EscrowPayments.AsNoTracking().SingleAsync(p => p.JobContractId == hire.ContractId));

    private Task<Payout> PayoutAsync(Hire hire) =>
        factory.WithDbAsync(db => db.Payouts.AsNoTracking().SingleAsync(p => p.JobContractId == hire.ContractId));

    private Task<TaskItem> TaskAsync(Hire hire) =>
        factory.WithDbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == hire.TaskId));

    private Task<string> EmailOfAsync(Guid accountId) =>
        factory.WithDbAsync(db => db.UserAccounts.Where(a => a.Id == accountId).Select(a => a.Email).SingleAsync());

    private Task<int> CountEventsAsync(string eventName, Guid id) =>
        factory.WithDbAsync(db => db.OutboxMessages.CountAsync(m => m.EventName == eventName && m.Content.Contains(id.ToString())));

    private Task<ErrorOr<Success>> SendAsync(ICommand<ErrorOr<Success>> command) =>
        factory.WithScopeAsync(async sp => await sp.GetRequiredService<ISender>().Send(command));

    private List<EmailMessage> AdminAlertsAbout(Guid contractId) =>
        factory.Emails.SentTo(TaskMarketApiFactory.AdminEmail)
            .Where(m => m.Subject == AdminAlertSubject && m.TextBody.Contains($"contract {contractId}", StringComparison.Ordinal))
            .ToList();

    private List<FakePaymentCall> PayoutCalls(Guid escrowId) =>
        factory.PaymentGateway.Calls
            .Where(c => c.Operation == FakePaymentGateway.PayoutOperation
                        && c.IdempotencyKey.StartsWith($"{escrowId}:", StringComparison.Ordinal))
            .ToList();

    private List<FakePaymentCall> PayoutsApplied(Guid escrowId) =>
        factory.PaymentGateway.Applied
            .Where(c => c.Operation == FakePaymentGateway.PayoutOperation
                        && c.IdempotencyKey.StartsWith($"{escrowId}:", StringComparison.Ordinal))
            .ToList();

    private static async Task ShouldBeProblemAsync(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        response.StatusCode.ShouldBe(status);
        if (code is not null)
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            problem.GetProperty("code").GetString().ShouldBe(code);
        }
    }
}

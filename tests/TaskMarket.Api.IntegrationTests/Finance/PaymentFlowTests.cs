using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ErrorOr;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Execution.Queries;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Application.Marketplace.Queries;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Marketplace;
using TaskMarket.Infrastructure.Payments;

namespace TaskMarket.Api.IntegrationTests.Finance;

/// <summary>
/// Phase 3a end to end with the real FakePaymentGateway: rows 2.1 to 2.3, P9 (HireCancelled), P10 and P11,
/// the "state moved on" cases, and running System commands twice (spec section 16).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed partial class PaymentFlowTests(TaskMarketApiFactory factory) : IDisposable
{
    private const int Plumbing = 1;
    private const decimal Price = 100m;
    private const string Token = "fake-payment-method-token";
    private static readonly TimeSpan PastPaymentWindow = TimeSpan.FromHours(25);
    private static readonly TimeSpan PastRetryDelay = TimeSpan.FromMinutes(2);

    public void Dispose()
    {
        factory.Clock.Reset();
        UseGateway();
        factory.TestGateway.VoidOutcome = null;
    }

    // ---- Phase 3a "done": hire -> authorize -> P11 capture -> funded, and the P10 timer then does nothing

    [Fact]
    public async Task Direct_offer_hire_is_paid_into_escrow_and_the_timer_leaves_it_alone()
    {
        var hire = await HireByDirectOfferAsync();

        var response = await AuthorizeAsync(hire);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = (await response.Content.ReadFromJsonAsync<AuthorizePaymentMethodResult>())!;
        body.Status.ShouldBe(nameof(EscrowPaymentStatus.Authorized));
        (await PaymentAsync(hire)).Id.ShouldBe(body.EscrowPaymentId);

        await factory.DrainOutboxAsync(); // P11

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Funded);
        payment.Amount.ShouldBe(Price);
        payment.CustomerAccountId.ShouldBe(hire.CustomerId);
        GatewayCalls(payment).ShouldBe(
        [
            new FakePaymentCall(FakePaymentGateway.AuthorizeOperation, $"{payment.Id}:authorize-1", Price),
            new FakePaymentCall(FakePaymentGateway.CaptureOperation, $"{payment.Id}:capture-1", Price),
        ]);
        (await CountEventsAsync(nameof(PaymentMethodAuthorized), payment.Id)).ShouldBe(1);
        (await CountEventsAsync(nameof(EscrowFunded), payment.Id)).ShouldBe(1);

        // D-079: the policy on EscrowFunded gives the contract its own Funded status.
        var contract = await ContractAsync(hire);
        contract.Status.ShouldBe(JobContractStatus.Funded);
        contract.FundedAtUtc.ShouldNotBeNull();
        (await CountEventsAsync(nameof(ContractMarkedFunded), hire.ContractId)).ShouldBe(1);

        factory.Clock.Advance(PastPaymentWindow);
        await factory.RunDueJobsAsync(); // P10 fires: the state has moved on
        await factory.DrainOutboxAsync();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Assigned);
        (await CountEventsAsync(nameof(HireCancelled), hire.ContractId)).ShouldBe(0);
    }

    [Fact]
    public async Task Bid_hire_is_paid_into_escrow()
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var (contractor, contractorId, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city);
        (await customer.PostAsync($"/api/tasks/{taskId}/publish", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var bid = await contractor.PostAsJsonAsync($"/api/tasks/{taskId}/bids", new SubmitBidRequest(Price, InDays(7)));
        bid.EnsureSuccessStatusCode();
        var bidId = (await bid.Content.ReadFromJsonAsync<SubmitBidResponse>())!.BidId;
        (await customer.PostAsync($"/api/bids/{bidId}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var contractId = await factory.WithDbAsync(db => db.JobContracts.Where(c => c.TaskId == taskId).Select(c => c.Id).SingleAsync());
        var hire = new Hire(customer, customerId, contractor, contractorId, profileId, taskId, contractId);

        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await factory.DrainOutboxAsync();

        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Funded);
    }

    // ---- 2.1 failures and retries

    [Fact]
    public async Task Declined_authorization_is_recorded_and_the_customer_can_retry_within_the_window()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(authorize: FakePaymentOutcome.Decline);

        var declined = await AuthorizeAsync(hire);

        await ShouldBeProblemAsync(declined, HttpStatusCode.Conflict, "EscrowPayment.AuthorizationDeclined");
        var failed = await PaymentAsync(hire);
        failed.Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        failed.LastFailureCode.ShouldBe(FakePaymentGateway.DeclinedCode);
        (await CountEventsAsync(nameof(PaymentAuthorizationFailed), failed.Id)).ShouldBe(1);

        await factory.DrainOutboxAsync();
        GatewayCalls(failed).ShouldNotContain(c => c.Operation == FakePaymentGateway.CaptureOperation); // P11 did not run

        UseGateway();
        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await factory.DrainOutboxAsync();

        var funded = await PaymentAsync(hire);
        funded.Status.ShouldBe(EscrowPaymentStatus.Funded);
        funded.AuthorizationAttempt.ShouldBe(2);
        GatewayCalls(funded).Select(c => c.IdempotencyKey).ShouldBe(
            [$"{funded.Id}:authorize-1", $"{funded.Id}:authorize-2", $"{funded.Id}:capture-2"]);
    }

    // D-094: the retry asks the gateway about the unanswered key first; it was never carried out, so attempt 2 starts.
    [Fact]
    public async Task Unknown_authorization_outcome_returns_503_and_the_retry_checks_its_status_first()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(authorize: FakePaymentOutcome.Unavailable);

        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.ServiceUnavailable, "EscrowPayment.GatewayUnavailable");
        var unconfirmed = await PaymentAsync(hire);
        unconfirmed.Status.ShouldBe(EscrowPaymentStatus.Authorizing);
        unconfirmed.IsAuthorizationUnconfirmed.ShouldBeTrue();

        UseGateway();
        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var payment = await PaymentAsync(hire);
        payment.AuthorizationAttempt.ShouldBe(2);
        payment.Status.ShouldBe(EscrowPaymentStatus.Authorized);
        GatewayCalls(payment).Select(c => (c.Operation, c.IdempotencyKey)).ShouldBe(
        [
            (FakePaymentGateway.AuthorizeOperation, $"{payment.Id}:authorize-1"),
            (FakePaymentGateway.StatusOperation, $"{payment.Id}:authorize-1"),
            (FakePaymentGateway.AuthorizeOperation, $"{payment.Id}:authorize-2"),
        ]);
    }

    [Fact]
    public async Task Authorizing_again_after_success_is_refused()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();

        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.Conflict, "EscrowPayment.AlreadyAuthorized");

        await factory.DrainOutboxAsync(); // funded, and the contract is marked Funded
        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.Conflict, "JobContract.NotAwaitingPayment");
    }

    [Fact]
    public async Task Authorize_is_refused_after_the_payment_window()
    {
        var hire = await HireByDirectOfferAsync();
        factory.Clock.Advance(PastPaymentWindow);

        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.Conflict, "JobContract.PaymentWindowClosed");
        (await factory.WithDbAsync(db => db.EscrowPayments.AnyAsync(p => p.JobContractId == hire.ContractId))).ShouldBeFalse();
    }

    [Fact]
    public async Task Only_the_customer_of_the_contract_can_authorize()
    {
        var hire = await HireByDirectOfferAsync();
        var (stranger, _) = await factory.CreateCustomerAsync("stranger");

        await ShouldBeProblemAsync(await AuthorizeAsync(hire, stranger), HttpStatusCode.Forbidden, "JobContract.NotCustomer");
        await ShouldBeProblemAsync(await AuthorizeAsync(hire, hire.Contractor), HttpStatusCode.Forbidden, "JobContract.NotCustomer");
    }

    [Fact]
    public async Task Authorize_validates_the_contract_and_the_token()
    {
        var hire = await HireByDirectOfferAsync();

        var unknown = await hire.Customer.PostAsJsonAsync(
            $"/api/job-contracts/{Guid.NewGuid()}/authorize-payment", new AuthorizePaymentMethodRequest(Token));
        await ShouldBeProblemAsync(unknown, HttpStatusCode.NotFound, "JobContract.NotFound");

        var empty = await hire.Customer.PostAsJsonAsync(
            $"/api/job-contracts/{hire.ContractId}/authorize-payment", new AuthorizePaymentMethodRequest(" "));
        empty.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_payment_method_token_is_not_stored()
    {
        var hire = await HireByDirectOfferAsync();
        var token = $"secret-{Guid.NewGuid():N}";

        (await AuthorizeAsync(hire, token: token)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        (await factory.WithDbAsync(db => db.OutboxMessages.CountAsync(m => m.Content.Contains(token)))).ShouldBe(0);
        var payment = await PaymentAsync(hire);
        payment.GatewayAuthorizationReference.ShouldNotBe(token);
        payment.GatewayCaptureReference.ShouldNotBe(token);
    }

    // ---- 2.2 failures and retries

    [Fact]
    public async Task Declined_capture_notifies_the_customer_who_can_authorize_again_within_the_window()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(capture: FakePaymentOutcome.Decline);
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();

        await factory.DrainOutboxAsync();

        var failed = await PaymentAsync(hire);
        failed.Status.ShouldBe(EscrowPaymentStatus.FundingFailed);
        (await CountEventsAsync(nameof(EscrowFundingFailed), failed.Id)).ShouldBe(1);
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId))
            .ShouldContain(m => m.Subject == "TaskMarket: Your payment did not go through");

        UseGateway();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        var funded = await PaymentAsync(hire);
        funded.Status.ShouldBe(EscrowPaymentStatus.Funded);
        funded.AuthorizationAttempt.ShouldBe(2);
        funded.LastFailureCode.ShouldBeNull();
        GatewayCalls(funded).Where(c => c.Operation == FakePaymentGateway.CaptureOperation).Select(c => c.IdempotencyKey)
            .ShouldBe([$"{funded.Id}:capture-1", $"{funded.Id}:capture-2"]);
    }

    // D-073: money may have moved, so the hire is not cancelled while the capture outcome is unknown.
    [Fact]
    public async Task Unknown_capture_outcome_blocks_CancelHire_until_the_capture_succeeds()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(capture: FakePaymentOutcome.Unavailable);
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Capturing);

        factory.Clock.Advance(PastPaymentWindow);
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Assigned);

        UseGateway();
        factory.Clock.Advance(PastRetryDelay);
        await factory.RunDueJobsAsync();
        factory.Clock.Advance(PastRetryDelay);
        await factory.RunDueJobsAsync(); // CancelHire runs again and sees the funded escrow
        await factory.DrainOutboxAsync();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Funded);
        GatewayCalls(payment).Where(c => c.Operation == FakePaymentGateway.CaptureOperation)
            .Select(c => c.IdempotencyKey).Distinct().ShouldBe([$"{payment.Id}:capture-1"]);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded); // confirmed after the window (D-079)
        (await CountEventsAsync(nameof(HireCancelled), hire.ContractId)).ShouldBe(0);
    }

    [Fact]
    public async Task Unknown_capture_outcome_that_ends_in_a_decline_lets_CancelHire_finish()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(capture: FakePaymentOutcome.Unavailable);
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        factory.Clock.Advance(PastPaymentWindow);
        await factory.RunDueJobsAsync();

        UseGateway(capture: FakePaymentOutcome.Decline);
        factory.Clock.Advance(PastRetryDelay);
        await factory.RunDueJobsAsync();
        factory.Clock.Advance(PastRetryDelay);
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Voided); // definite decline, so the hold is released (D-083)
        payment.NeedsAdmin.ShouldBeFalse();
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Draft);
    }

    // ---- 2.3 CancelHire, P9

    [Fact]
    public async Task Unpaid_hire_is_cancelled_after_the_window_and_the_task_returns_to_draft()
    {
        var hire = await HireByDirectOfferAsync();
        var beforeCancel = await hire.Contractor.GetFromJsonAsync<TaskDto>($"/api/tasks/{hire.TaskId}");
        beforeCancel!.Private.ShouldNotBeNull();

        factory.Clock.Advance(PastPaymentWindow);
        var results = await factory.RunDueJobsAsync();
        results.ShouldContain(r => r.Command.Equals(new CancelHire(hire.ContractId)) && !r.Result.IsError);
        await factory.DrainOutboxAsync(); // P9 and the notifications

        var contract = await ContractAsync(hire);
        contract.Status.ShouldBe(JobContractStatus.HireCancelled);
        contract.IsActive.ShouldBeFalse();
        var task = await TaskAsync(hire);
        task.Status.ShouldBe(TaskItemStatus.Draft);
        task.JobContractId.ShouldBeNull();
        (await CountEventsAsync(nameof(HireCancelled), hire.ContractId)).ShouldBe(1);
        (await CountEventsAsync(nameof(TaskReturnedToDraft), hire.TaskId)).ShouldBe(1);
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId)).ShouldContain(m => m.Subject == "TaskMarket: Your hire was cancelled");
        factory.Emails.SentTo(await EmailOfAsync(hire.ContractorId)).ShouldContain(m => m.Subject == "TaskMarket: A hire was cancelled");

        // D-075: the contractor no longer sees the customer's address and phone.
        var afterCancel = await hire.Contractor.GetFromJsonAsync<TaskDto>($"/api/tasks/{hire.TaskId}");
        afterCancel!.Private.ShouldBeNull();

        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.Conflict, "JobContract.NotAwaitingPayment");
    }

    [Fact]
    public async Task A_task_whose_hire_was_cancelled_can_be_offered_hired_and_paid_again()
    {
        var hire = await HireByDirectOfferAsync();
        factory.Clock.Advance(PastPaymentWindow);
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync();

        var offerId = await SendOfferAsync(hire.Customer, hire.TaskId, hire.ProfileId);
        (await hire.Contractor.PostAsync($"/api/direct-offers/{offerId}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        var task = await TaskAsync(hire);
        task.Status.ShouldBe(TaskItemStatus.Assigned);
        task.JobContractId.ShouldNotBeNull();
        task.JobContractId.ShouldNotBe(hire.ContractId);
        (await factory.WithDbAsync(db => db.JobContracts.CountAsync(c => c.TaskId == hire.TaskId))).ShouldBe(2);
        (await hire.Contractor.GetFromJsonAsync<TaskDto>($"/api/tasks/{hire.TaskId}"))!.Private.ShouldNotBeNull();

        var second = hire with { ContractId = task.JobContractId!.Value };
        (await AuthorizeAsync(second)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        (await PaymentAsync(second)).Status.ShouldBe(EscrowPaymentStatus.Funded);
    }

    // ---- State moved on, and running System commands twice (spec section 16)

    [Fact]
    public async Task No_capture_happens_after_the_hire_was_cancelled()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode(); // authorized, P11 has not run yet

        factory.Clock.Advance(PastPaymentWindow);
        (await SendAsync(new CancelHire(hire.ContractId))).IsError.ShouldBeFalse();
        await factory.DrainOutboxAsync(); // P11 runs now, then VoidAuthorization

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Voided);
        GatewayCalls(payment).ShouldNotContain(c => c.Operation == FakePaymentGateway.CaptureOperation);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
    }

    [Fact]
    public async Task No_capture_starts_after_the_window_even_before_CancelHire_ran()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        factory.Clock.Advance(PastPaymentWindow);

        await factory.DrainOutboxAsync();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Authorized);
        GatewayCalls(payment).ShouldNotContain(c => c.Operation == FakePaymentGateway.CaptureOperation);
    }

    [Fact]
    public async Task CaptureEscrowFunds_twice_captures_once()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var payment = await PaymentAsync(hire);

        (await SendAsync(new CaptureEscrowFunds(payment.Id, hire.ContractId, 1))).IsError.ShouldBeFalse();

        GatewayCalls(payment).Count(c => c.Operation == FakePaymentGateway.CaptureOperation).ShouldBe(1);
        (await CountEventsAsync(nameof(EscrowFunded), payment.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task A_stale_capture_for_an_older_attempt_does_nothing()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(authorize: FakePaymentOutcome.Decline);
        await AuthorizeAsync(hire);
        UseGateway();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode(); // attempt 2, P11 has not run
        var payment = await PaymentAsync(hire);

        (await SendAsync(new CaptureEscrowFunds(payment.Id, hire.ContractId, 1))).IsError.ShouldBeFalse();

        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Authorized);
        GatewayCalls(payment).ShouldNotContain(c => c.Operation == FakePaymentGateway.CaptureOperation);
    }

    [Fact]
    public async Task CaptureEscrowFunds_for_an_unknown_payment_is_an_error_so_the_outbox_retries()
    {
        var result = await SendAsync(new CaptureEscrowFunds(Guid.NewGuid(), Guid.NewGuid(), 1));

        result.FirstError.Code.ShouldBe("EscrowPayment.NotFound");
    }

    [Fact]
    public async Task CancelHire_and_ReturnTaskToDraft_twice_raise_their_events_once()
    {
        var hire = await HireByDirectOfferAsync();
        factory.Clock.Advance(PastPaymentWindow);

        (await SendAsync(new CancelHire(hire.ContractId))).IsError.ShouldBeFalse();
        (await SendAsync(new CancelHire(hire.ContractId))).IsError.ShouldBeFalse();
        await factory.DrainOutboxAsync();
        (await SendAsync(new ReturnTaskToDraft(hire.TaskId, null, null, hire.ContractId))).IsError.ShouldBeFalse();

        (await CountEventsAsync(nameof(HireCancelled), hire.ContractId)).ShouldBe(1);
        (await CountEventsAsync(nameof(TaskReturnedToDraft), hire.TaskId)).ShouldBe(1);
    }

    [Fact]
    public async Task CancelHire_before_the_deadline_does_nothing()
    {
        var hire = await HireByDirectOfferAsync();

        (await SendAsync(new CancelHire(hire.ContractId))).IsError.ShouldBeFalse();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment);
    }

    // ---- Read model "Contract status, scheduled date, escrow state"

    [Fact]
    public async Task The_customer_sees_the_payment_details_and_the_contractor_only_whether_it_is_funded()
    {
        var hire = await HireByDirectOfferAsync();
        var path = $"/api/job-contracts/{hire.ContractId}";

        var unpaid = (await hire.Customer.GetFromJsonAsync<JobContractDto>(path))!;
        unpaid.Escrow.ShouldBeNull();
        unpaid.Status.ShouldBe(nameof(JobContractStatus.AwaitingPayment));
        unpaid.Price.ShouldBe(Price);
        unpaid.PaymentDueAtUtc.ShouldBe((await ContractAsync(hire)).PaymentDueAtUtc, TimeSpan.FromMilliseconds(1));

        UseGateway(authorize: FakePaymentOutcome.Decline);
        await AuthorizeAsync(hire);

        var customerView = (await hire.Customer.GetFromJsonAsync<JobContractDto>(path))!;
        customerView.Escrow!.Status.ShouldBe(nameof(EscrowPaymentStatus.AuthorizationFailed));
        customerView.Escrow.LastFailureCode.ShouldBe(FakePaymentGateway.DeclinedCode);
        customerView.Escrow.AuthorizationAttempt.ShouldBe(1);

        var contractorView = (await hire.Contractor.GetFromJsonAsync<JobContractDto>(path))!;
        contractorView.Escrow!.Status.ShouldBe(JobContractDto.EscrowPending);
        contractorView.Escrow.LastFailureCode.ShouldBeNull();
        contractorView.Escrow.AuthorizationAttempt.ShouldBeNull();

        UseGateway();
        await AuthorizeAsync(hire);
        await factory.DrainOutboxAsync();

        var funded = (await hire.Contractor.GetFromJsonAsync<JobContractDto>(path))!;
        funded.Status.ShouldBe(nameof(JobContractStatus.Funded));
        funded.FundedAtUtc.ShouldNotBeNull();
        funded.Escrow!.Status.ShouldBe(nameof(EscrowPaymentStatus.Funded));
        funded.Escrow.FundedAtUtc.ShouldNotBeNull();
        factory.Emails.SentTo(await EmailOfAsync(hire.ContractorId)).ShouldContain(m => m.Subject == "TaskMarket: The job is funded");
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId)).ShouldContain(m => m.Subject == "TaskMarket: Payment received");
    }

    [Fact]
    public async Task Gateway_references_are_not_returned_by_the_read_model()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var payment = await PaymentAsync(hire);

        var json = await hire.Customer.GetStringAsync($"/api/job-contracts/{hire.ContractId}");

        json.ShouldNotContain(payment.GatewayAuthorizationReference!);
        json.ShouldNotContain(payment.GatewayCaptureReference!);
    }

    [Fact]
    public async Task Only_the_two_parties_can_read_a_contract_and_it_is_listed_for_both()
    {
        var hire = await HireByDirectOfferAsync();
        var (stranger, _) = await factory.CreateCustomerAsync("stranger");

        await ShouldBeProblemAsync(
            await stranger.GetAsync($"/api/job-contracts/{hire.ContractId}"), HttpStatusCode.Forbidden, "JobContract.NotParticipant");
        await ShouldBeProblemAsync(
            await hire.Customer.GetAsync($"/api/job-contracts/{Guid.NewGuid()}"), HttpStatusCode.NotFound, "JobContract.NotFound");

        foreach (var client in new[] { hire.Customer, hire.Contractor })
        {
            var mine = (await client.GetFromJsonAsync<PagedResult<JobContractDto>>("/api/job-contracts/mine?page=1&pageSize=10"))!;
            mine.TotalCount.ShouldBe(1);
            mine.Items.ShouldHaveSingleItem().Id.ShouldBe(hire.ContractId);
        }

        (await stranger.GetFromJsonAsync<PagedResult<JobContractDto>>("/api/job-contracts/mine"))!.TotalCount.ShouldBe(0);
        (await hire.Customer.GetAsync("/api/job-contracts/mine?pageSize=1000")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---- Helpers

    private sealed record Hire(
        HttpClient Customer, Guid CustomerId, HttpClient Contractor, Guid ContractorId, Guid ProfileId, Guid TaskId, Guid ContractId);

    private void UseGateway(
        FakePaymentOutcome authorize = FakePaymentOutcome.Succeed, FakePaymentOutcome capture = FakePaymentOutcome.Succeed) =>
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions { AuthorizeOutcome = authorize, CaptureOutcome = capture };

    private DateTime InDays(int days) => factory.Clock.UtcNow.AddDays(days);

    private async Task<Hire> HireByDirectOfferAsync(TimeSpan? scheduledIn = null)
    {
        var city = TaskMarketApiFactory.NewCity();
        var (customer, customerId) = await factory.CreateCustomerAsync();
        var (contractor, contractorId, profileId) = await factory.CreateActiveContractorAsync(city, [Plumbing]);
        var taskId = await CreateDraftAsync(customer, city, scheduledIn);
        var offerId = await SendOfferAsync(customer, taskId, profileId, scheduledIn);
        (await contractor.PostAsync($"/api/direct-offers/{offerId}/accept", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // P7 hires
        var contractId = await factory.WithDbAsync(db => db.JobContracts.Where(c => c.SourceId == offerId).Select(c => c.Id).SingleAsync());
        return new Hire(customer, customerId, contractor, contractorId, profileId, taskId, contractId);
    }

    private async Task<Guid> CreateDraftAsync(HttpClient customer, string city, TimeSpan? scheduledIn = null)
    {
        var response = await customer.PostAsJsonAsync("/api/tasks",
            new TaskDraftRequest("Fix tap", null, Plumbing, city, "Main Street 1", "1", null, ScheduledAt(scheduledIn), null, null));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreateTaskDraftResponse>())!.TaskId;
    }

    private DateTime ScheduledAt(TimeSpan? scheduledIn) => factory.Clock.UtcNow + (scheduledIn ?? TimeSpan.FromDays(7));

    private async Task<Guid> SendOfferAsync(HttpClient customer, Guid taskId, Guid profileId, TimeSpan? scheduledIn = null)
    {
        var response = await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
            new SendDirectOfferRequest(profileId, Price, ScheduledAt(scheduledIn)));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SendDirectOfferResponse>())!.DirectOfferId;
    }

    private Task<HttpResponseMessage> AuthorizeAsync(Hire hire, HttpClient? client = null, string token = Token) =>
        (client ?? hire.Customer).PostAsJsonAsync(
            $"/api/job-contracts/{hire.ContractId}/authorize-payment", new AuthorizePaymentMethodRequest(token));

    private Task<EscrowPayment> PaymentAsync(Hire hire) =>
        factory.WithDbAsync(db => db.EscrowPayments.AsNoTracking().SingleAsync(p => p.JobContractId == hire.ContractId));

    private Task<JobContract> ContractAsync(Hire hire) =>
        factory.WithDbAsync(db => db.JobContracts.AsNoTracking().SingleAsync(c => c.Id == hire.ContractId));

    private Task<TaskItem> TaskAsync(Hire hire) =>
        factory.WithDbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == hire.TaskId));

    private Task<string> EmailOfAsync(Guid accountId) =>
        factory.WithDbAsync(db => db.UserAccounts.Where(a => a.Id == accountId).Select(a => a.Email).SingleAsync());

    private List<FakePaymentCall> GatewayCalls(EscrowPayment payment) =>
        factory.PaymentGateway.Calls.Where(c => c.IdempotencyKey.StartsWith($"{payment.Id}:", StringComparison.Ordinal)).ToList();

    private Task<int> CountEventsAsync(string eventName, Guid id) =>
        factory.WithDbAsync(db => db.OutboxMessages.CountAsync(m => m.EventName == eventName && m.Content.Contains(id.ToString())));

    private Task<ErrorOr<Success>> SendAsync(ICommand<ErrorOr<Success>> command) =>
        factory.WithScopeAsync(async sp => await sp.GetRequiredService<ISender>().Send(command));

    private static async Task ShouldBeProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.ShouldBe(status);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe(code);
    }
}

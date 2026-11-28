using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Finance.Queries;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Infrastructure.Payments;

namespace TaskMarket.Api.IntegrationTests.Finance;

/// <summary>
/// Phase 4a Admin payment tools (D-109 to D-112) and the "things to look at" A, B and C of docs/PHASE-4-REVIEW.md.
/// </summary>
public sealed partial class PaymentFlowTests
{
    private const string Note = "Checked with the provider's support on the phone.";

    // ---- Phase 4a end to end: a failed refund is listed, checked, and refunded with a new key after "did not happen"

    [Fact]
    public async Task Done_4a_a_failed_refund_is_listed_checked_and_refunded_with_a_new_key_after_did_not_happen()
    {
        var (hire, payment) = await RefundFailedAsync();
        var (admin, adminId) = await AdminAsync();

        // Listed, with its details and every gateway call so far.
        var issues = await IssuesAsync(admin);
        var issue = issues.Items.Where(i => i.Id == payment.Id).ShouldHaveSingleItem();
        issue.Kind.ShouldBe("EscrowPayment");
        issue.Operation.ShouldBe(nameof(PaymentOperation.Refund));
        issue.JobContractId.ShouldBe(hire.ContractId);
        issue.LastFailureCode.ShouldBe(FakePaymentGateway.DeclinedCode);

        var details = await EscrowDetailsAsync(admin, payment.Id);
        details.Status.ShouldBe(nameof(EscrowPaymentStatus.RefundFailed));
        details.ContractStatus.ShouldBe(nameof(JobContractStatus.HireCancelled));
        details.StuckOperationKey.ShouldBe($"{payment.Id}:refund-1");
        details.GatewayCalls.Select(c => (c.Kind, c.IdempotencyKey)).ShouldContain((nameof(PaymentAuditKind.GatewayCall), $"{payment.Id}:authorize-1"));
        details.GatewayCalls.ShouldContain(c => c.IdempotencyKey == $"{payment.Id}:capture-1" && c.Kind == nameof(PaymentAuditKind.StatusCheck)
                                                && c.Outcome == "Succeeded");
        details.GatewayCalls.Last().ShouldSatisfyAllConditions(
            c => c.IdempotencyKey.ShouldBe($"{payment.Id}:refund-1"),
            c => c.Outcome.ShouldBe("Declined"),
            c => c.FailureCode.ShouldBe(FakePaymentGateway.DeclinedCode));
        details.LastGatewayAnswer!.IdempotencyKey.ShouldBe($"{payment.Id}:refund-1");
        details.AdminActions.ShouldBeEmpty();

        // "Check the gateway again now": the answer is shown and stored, nothing else changes (D-111).
        var check = await (await admin.PostAsync($"/api/admin/escrow-payments/{payment.Id}/check-gateway", null))
            .Content.ReadFromJsonAsync<GatewayCheckResult>();
        check!.IdempotencyKey.ShouldBe($"{payment.Id}:refund-1");
        check.Status.ShouldBe("Failed");
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.RefundFailed);

        // "Did not happen" → the refund starts once more, with a new key (D-112).
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions();
        (await RecordAsync(admin, payment.Id, AdminPaymentResult.DidNotHappen)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await factory.RunDueJobsAsync(); // RefundEscrowInFull
        await factory.DrainOutboxAsync();

        var refunded = await PaymentAsync(hire);
        refunded.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        refunded.NeedsAdmin.ShouldBeFalse();
        factory.PaymentGateway.Applied.Where(c => c.Operation == FakePaymentGateway.RefundOperation
                                                  && c.IdempotencyKey.StartsWith($"{payment.Id}:", StringComparison.Ordinal))
            .ShouldHaveSingleItem().IdempotencyKey.ShouldBe($"{payment.Id}:refund-1-2");
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId)).ShouldContain(m => m.Subject == "TaskMarket: Your payment was refunded");
        (await IssuesAsync(admin)).Items.ShouldNotContain(i => i.Id == payment.Id);

        // Every Admin action is saved with who did it and when.
        var after = await EscrowDetailsAsync(admin, payment.Id);
        after.AdminActions.Select(a => a.Kind).ShouldBe([nameof(PaymentAuditKind.AdminCheck), nameof(PaymentAuditKind.AdminRecordedResult)]);
        after.AdminActions.ShouldAllBe(a => a.AdminAccountId == adminId && a.AdminEmail == TaskMarketApiFactory.AdminEmail);
        after.AdminActions[1].Outcome.ShouldBe(nameof(AdminPaymentResult.DidNotHappen));
        after.AdminActions[1].Note.ShouldBe(Note);
        after.AdminActions[1].AtUtc.ShouldBeGreaterThanOrEqualTo(after.AdminActions[0].AtUtc);
        after.GatewayCalls.Last().ShouldSatisfyAllConditions(
            c => c.IdempotencyKey.ShouldBe($"{payment.Id}:refund-1-2"),
            c => c.Outcome.ShouldBe("Succeeded"));
    }

    // ---- A. Two Admins on the same item

    [Fact]
    public async Task A_Two_Admin_results_at_the_same_moment_only_one_counts()
    {
        var (hire, payment) = await RefundFailedAsync();
        var (admin, _) = await AdminAsync();
        var (secondAdmin, _) = await AdminAsync();
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions();

        var responses = await Task.WhenAll(
            RecordAsync(admin, payment.Id, AdminPaymentResult.DidNotHappen),
            RecordAsync(secondAdmin, payment.Id, AdminPaymentResult.DidNotHappen));

        responses.Select(r => r.StatusCode).ShouldBe([HttpStatusCode.NoContent, HttpStatusCode.Conflict], ignoreOrder: true);
        (await PaymentAsync(hire)).RefundAttempt.ShouldBe(2); // not 3: the second one changed nothing
        (await AdminResultsAsync(payment.Id)).ShouldBe(1);

        // And later, once nothing is waiting for an Admin, another result is refused.
        await ShouldBeProblemAsync(await RecordAsync(admin, payment.Id, AdminPaymentResult.Succeeded, "ref-1"),
            HttpStatusCode.Conflict, "EscrowPayment.NotWaitingForAdmin");
    }

    [Fact]
    public async Task A_Two_Admin_results_for_one_payout_at_the_same_moment_only_one_counts()
    {
        var (_, payout) = await FailedPayoutAsync();
        var (admin, _) = await AdminAsync();
        var (secondAdmin, _) = await AdminAsync();

        var responses = await Task.WhenAll(
            RecordPayoutAsync(admin, payout.Id, AdminPaymentResult.DidNotHappen),
            RecordPayoutAsync(secondAdmin, payout.Id, AdminPaymentResult.DidNotHappen));

        responses.Select(r => r.StatusCode).ShouldBe([HttpStatusCode.NoContent, HttpStatusCode.Conflict], ignoreOrder: true);
        (await factory.WithDbAsync(db => db.Payouts.AsNoTracking().SingleAsync(p => p.Id == payout.Id))).Attempt.ShouldBe(2);
        (await AdminResultsAsync(payout.EscrowPaymentId, payout.Id)).ShouldBe(1);
    }

    // ---- B. A new key only after "did not happen"; "succeeded" never calls the gateway; "check" changes nothing

    [Fact]
    public async Task B_A_failed_payout_gets_a_new_key_only_after_did_not_happen_and_is_then_paid_once()
    {
        var (hire, payout) = await FailedPayoutAsync();
        var (admin, _) = await AdminAsync();
        var keys = PayoutKeys(payout.EscrowPaymentId);
        keys.Distinct().ShouldBe([$"{payout.EscrowPaymentId}:payout-1"]); // all no-answer retries kept the key

        var issue = (await IssuesAsync(admin)).Items.Where(i => i.Id == payout.Id).ShouldHaveSingleItem();
        issue.Kind.ShouldBe("Payout");
        issue.Operation.ShouldBe(nameof(PaymentOperation.Payout));
        issue.Amount.ShouldBe(90m);

        var check = await (await admin.PostAsync($"/api/admin/payouts/{payout.Id}/check-gateway", null))
            .Content.ReadFromJsonAsync<GatewayCheckResult>();
        check!.IdempotencyKey.ShouldBe($"{payout.EscrowPaymentId}:payout-1");
        (await PayoutRowAsync(payout.Id)).Status.ShouldBe(PayoutStatus.Failed); // the check changed nothing
        PayoutKeys(payout.EscrowPaymentId).Count.ShouldBe(keys.Count); // and made no payout call

        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions();
        (await RecordPayoutAsync(admin, payout.Id, AdminPaymentResult.DidNotHappen)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await factory.RunDueJobsAsync(); // PayoutContractor attempt 2
        await factory.DrainOutboxAsync();

        var paid = await PayoutRowAsync(payout.Id);
        paid.Status.ShouldBe(PayoutStatus.PaidOut);
        paid.Attempt.ShouldBe(2);
        PayoutKeys(payout.EscrowPaymentId).Last().ShouldBe($"{payout.EscrowPaymentId}:payout-2");
        factory.PaymentGateway.Applied.Where(c => c.Operation == FakePaymentGateway.PayoutOperation
                                                  && c.IdempotencyKey.StartsWith($"{payout.EscrowPaymentId}:", StringComparison.Ordinal))
            .ShouldHaveSingleItem().Amount.ShouldBe(90m);
        factory.Emails.SentTo(await EmailOfAsync(hire.ContractorId)).ShouldContain(m => m.Subject == "TaskMarket: You have been paid");

        var details = (await admin.GetFromJsonAsync<PayoutDetailsDto>($"/api/admin/payouts/{payout.Id}"))!;
        details.IdempotencyKey.ShouldBe($"{payout.EscrowPaymentId}:payout-2");
        details.GatewayCalls.Count(c => c.IdempotencyKey.EndsWith(":payout-1", StringComparison.Ordinal)).ShouldBe(keys.Count);
        details.AdminActions.Select(a => a.Kind).ShouldBe([nameof(PaymentAuditKind.AdminCheck), nameof(PaymentAuditKind.AdminRecordedResult)]);
    }

    [Fact]
    public async Task B_Admin_succeeded_settles_a_failed_payout_without_calling_the_gateway()
    {
        var (hire, payout) = await FailedPayoutAsync();
        var (admin, _) = await AdminAsync();
        var calls = factory.PaymentGateway.Calls.Count;

        (await RecordPayoutAsync(admin, payout.Id, AdminPaymentResult.Succeeded, "provider-payout-77")).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
        await factory.DrainOutboxAsync();
        await factory.RunDueJobsAsync();

        var paid = await PayoutRowAsync(payout.Id);
        paid.Status.ShouldBe(PayoutStatus.PaidOut);
        paid.GatewayReference.ShouldBe("provider-payout-77");
        paid.Attempt.ShouldBe(1);
        factory.PaymentGateway.Calls.Count.ShouldBe(calls);
        (await CountEventsAsync(nameof(ContractorPaidOut), payout.Id)).ShouldBe(1);
        factory.Emails.SentTo(await EmailOfAsync(hire.ContractorId)).ShouldContain(m => m.Subject == "TaskMarket: You have been paid");
    }

    [Fact]
    public async Task B_Admin_records_a_failed_void_as_did_not_happen_and_it_is_voided_with_a_new_key()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        factory.TestGateway.VoidOutcome = FakePaymentOutcome.Decline;
        factory.Clock.Advance(PastPaymentWindow);
        await SendAsync(new CancelHire(hire.ContractId));
        await factory.DrainOutboxAsync();
        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.VoidFailed);
        var (admin, _) = await AdminAsync();

        factory.TestGateway.VoidOutcome = null;
        (await RecordAsync(admin, payment.Id, AdminPaymentResult.DidNotHappen)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await factory.RunDueJobsAsync(); // VoidAuthorization with the new key
        await factory.DrainOutboxAsync();

        var voided = await PaymentAsync(hire);
        voided.Status.ShouldBe(EscrowPaymentStatus.Voided);
        voided.NeedsAdmin.ShouldBeFalse();
        factory.PaymentGateway.Applied.ShouldContain(c => c.IdempotencyKey == $"{payment.Id}:void-1-2");
        ActiveHolds(voided).ShouldBe(0);
    }

    // ---- C. A capture confirmed by the Admin

    [Fact]
    public async Task C_Admin_confirms_a_timed_out_capture_and_the_contract_is_funded()
    {
        var hire = await HireByDirectOfferAsync();
        await RunOutOfCaptureRetriesAsync(hire, FakePaymentOutcome.Unavailable);
        var payment = await TimeOutConfirmationAsync(hire);
        var (admin, _) = await AdminAsync();

        (await RecordAsync(admin, payment.Id, AdminPaymentResult.Succeeded, "provider-capture-1")).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
        await factory.DrainOutboxAsync(); // EscrowFunded -> MarkContractFunded

        var funded = await PaymentAsync(hire);
        funded.Status.ShouldBe(EscrowPaymentStatus.Funded);
        funded.GatewayCaptureReference.ShouldBe("provider-capture-1");
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);
        factory.Jobs.Scheduled.Select(j => j.Command).OfType<RefundEscrowInFull>().ShouldNotContain(r => r.EscrowPaymentId == payment.Id);
    }

    [Fact]
    public async Task C_Admin_confirms_a_capture_after_the_hire_was_cancelled_and_the_money_is_refunded()
    {
        var hire = await CancelledAtTheDeadlineAsync(FakePaymentOutcome.Unavailable);
        var payment = await TimeOutConfirmationAsync(hire);
        var (admin, _) = await AdminAsync();

        (await RecordAsync(admin, payment.Id, AdminPaymentResult.Succeeded, "provider-capture-2")).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Refunding);
        await factory.RunDueJobsAsync(); // RefundEscrowInFull
        await factory.DrainOutboxAsync();

        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Refunded);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled); // never funded
        (await CountEventsAsync(nameof(EscrowFunded), payment.Id)).ShouldBe(0);
        factory.PaymentGateway.Applied.ShouldContain(c => c.IdempotencyKey == $"{payment.Id}:refund-1");
    }

    // ---- Timed-out authorizations (D-094)

    [Fact]
    public async Task Admin_records_that_a_timed_out_authorization_did_not_happen_and_the_payment_is_unlocked()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(authorize: FakePaymentOutcome.Unavailable);
        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var payment = await TimeOutConfirmationAsync(hire);
        payment.StuckOperationKey().ShouldBe($"{payment.Id}:authorize-1");
        var (admin, _) = await AdminAsync();

        (await RecordAsync(admin, payment.Id, AdminPaymentResult.DidNotHappen)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await factory.DrainOutboxAsync(); // the window is long over: the approved D-086 rule cancels the hire at once
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync();

        var unlocked = await PaymentAsync(hire);
        unlocked.Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        unlocked.NeedsAdmin.ShouldBeFalse();
        unlocked.LastFailureCode.ShouldBe(EscrowPayment.AdminDidNotHappenCode);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
        ActiveHolds(unlocked).ShouldBe(0);
    }

    [Fact]
    public async Task Admin_records_that_a_timed_out_authorization_succeeded_and_its_hold_is_voided()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(authorize: FakePaymentOutcome.Unavailable);
        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var payment = await TimeOutConfirmationAsync(hire);
        var (admin, _) = await AdminAsync();

        (await RecordAsync(admin, payment.Id, AdminPaymentResult.Succeeded, "provider-auth-9")).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
        for (var round = 0; round < 3; round++)
        {
            await factory.DrainOutboxAsync(); // PaymentAuthorizationFailed -> CancelHire -> HireCancelled -> VoidAuthorization
            await factory.RunDueJobsAsync();
        }

        var voided = await PaymentAsync(hire);
        voided.Status.ShouldBe(EscrowPaymentStatus.Voided);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
        factory.PaymentGateway.Calls.ShouldContain(c => c.Operation == FakePaymentGateway.VoidOperation
                                                        && c.IdempotencyKey == $"{payment.Id}:void-1");
    }

    // ---- Rules of the endpoints

    [Fact]
    public async Task Payment_tools_are_for_Admins_only_and_check_their_input_and_state()
    {
        var (hire, payment) = await RefundFailedAsync();
        var (admin, _) = await AdminAsync();

        (await hire.Customer.GetAsync("/api/admin/payment-issues")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await hire.Contractor.GetAsync($"/api/admin/escrow-payments/{payment.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await hire.Customer.PostAsync($"/api/admin/escrow-payments/{payment.Id}/check-gateway", null)).StatusCode
            .ShouldBe(HttpStatusCode.Forbidden);
        (await hire.Customer.PostAsJsonAsync($"/api/admin/escrow-payments/{payment.Id}/record-result",
            new RecordPaymentResultRequest(AdminPaymentResult.DidNotHappen, null, Note))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await RecordAsync(admin, payment.Id, AdminPaymentResult.DidNotHappen, note: " ")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await RecordAsync(admin, payment.Id, AdminPaymentResult.Succeeded)).StatusCode.ShouldBe(HttpStatusCode.BadRequest); // no reference
        (await admin.PostAsync("/api/admin/escrow-payments/" + payment.Id + "/record-result",
            JsonContent.Create(new { result = "Maybe", note = Note }))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await ShouldBeProblemAsync(await admin.GetAsync($"/api/admin/escrow-payments/{Guid.NewGuid()}"),
            HttpStatusCode.NotFound, "EscrowPayment.NotFound");
        await ShouldBeProblemAsync(await admin.GetAsync($"/api/admin/payouts/{Guid.NewGuid()}"), HttpStatusCode.NotFound, "Payout.NotFound");
        await ShouldBeProblemAsync(await RecordAsync(admin, Guid.NewGuid(), AdminPaymentResult.DidNotHappen),
            HttpStatusCode.NotFound, "EscrowPayment.NotFound");
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.RefundFailed); // nothing above changed it

        // A payment that needs no Admin cannot be checked or settled by hand.
        var paid = await HireByDirectOfferAsync();
        (await AuthorizeAsync(paid)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var funded = await PaymentAsync(paid);
        await ShouldBeProblemAsync(await admin.PostAsync($"/api/admin/escrow-payments/{funded.Id}/check-gateway", null),
            HttpStatusCode.Conflict, "EscrowPayment.NotWaitingForAdmin");
        await ShouldBeProblemAsync(await RecordAsync(admin, funded.Id, AdminPaymentResult.Succeeded, "ref"),
            HttpStatusCode.Conflict, "EscrowPayment.NotWaitingForAdmin");
        (await admin.GetFromJsonAsync<PagedResult<PaymentIssueDto>>("/api/admin/payment-issues?pageSize=100"))!.Items
            .ShouldNotContain(i => i.Id == funded.Id);
        (await admin.GetAsync("/api/admin/payment-issues?pageSize=1000")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Every_gateway_call_is_in_the_audit_log_with_its_key_and_answer()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var payment = await PaymentAsync(hire);
        var (admin, _) = await AdminAsync();

        var details = await EscrowDetailsAsync(admin, payment.Id);

        details.NeedsAdmin.ShouldBeFalse();
        details.StuckOperation.ShouldBeNull();
        details.CaptureReference.ShouldNotBeNull(); // the Admin sees references; the parties never do (D-080)
        details.GatewayCalls.Select(c => (c.Operation, c.IdempotencyKey, c.Outcome)).ShouldBe(
        [
            (nameof(PaymentOperation.Authorize), $"{payment.Id}:authorize-1", "Succeeded"),
            (nameof(PaymentOperation.Capture), $"{payment.Id}:capture-1", "Succeeded"),
        ]);
        details.GatewayCalls.ShouldAllBe(c => c.AdminAccountId == null && c.Reference != null);
        details.AdminActions.ShouldBeEmpty();
        (await factory.WithDbAsync(db => db.PaymentAuditEntries.AnyAsync(e => e.EscrowPaymentId == payment.Id
                                                                             && e.Outcome.Contains(Token)))).ShouldBeFalse();
    }

    // ---- Helpers

    private async Task<(HttpClient Client, Guid AccountId)> AdminAsync()
    {
        var admin = factory.CreateHttpsClient();
        await factory.LoginAsync(admin, TaskMarketApiFactory.AdminEmail, TaskMarketApiFactory.AdminPassword);
        var id = await factory.WithDbAsync(db => db.UserAccounts
            .Where(a => a.Email == TaskMarketApiFactory.AdminEmail).Select(a => a.Id).SingleAsync());
        return (admin, id);
    }

    private static async Task<PagedResult<PaymentIssueDto>> IssuesAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<PagedResult<PaymentIssueDto>>("/api/admin/payment-issues?pageSize=100"))!;

    private static async Task<EscrowPaymentDetailsDto> EscrowDetailsAsync(HttpClient admin, Guid escrowPaymentId) =>
        (await admin.GetFromJsonAsync<EscrowPaymentDetailsDto>($"/api/admin/escrow-payments/{escrowPaymentId}"))!;

    private static Task<HttpResponseMessage> RecordAsync(
        HttpClient admin, Guid escrowPaymentId, AdminPaymentResult result, string? reference = null, string note = Note) =>
        admin.PostAsJsonAsync($"/api/admin/escrow-payments/{escrowPaymentId}/record-result",
            new { result = result.ToString(), providerReference = reference, note });

    private static Task<HttpResponseMessage> RecordPayoutAsync(
        HttpClient admin, Guid payoutId, AdminPaymentResult result, string? reference = null) =>
        admin.PostAsJsonAsync($"/api/admin/payouts/{payoutId}/record-result",
            new { result = result.ToString(), providerReference = reference, note = Note });

    private Task<int> AdminResultsAsync(Guid escrowPaymentId, Guid? payoutId = null) =>
        factory.WithDbAsync(db => db.PaymentAuditEntries.CountAsync(e => e.EscrowPaymentId == escrowPaymentId
                                                                         && e.PayoutId == payoutId
                                                                         && e.Kind == PaymentAuditKind.AdminRecordedResult));

    private Task<Payout> PayoutRowAsync(Guid payoutId) =>
        factory.WithDbAsync(db => db.Payouts.AsNoTracking().SingleAsync(p => p.Id == payoutId));

    private List<string> PayoutKeys(Guid escrowPaymentId) =>
        factory.PaymentGateway.Calls.Where(c => c.Operation == FakePaymentGateway.PayoutOperation
                                                && c.IdempotencyKey.StartsWith($"{escrowPaymentId}:", StringComparison.Ordinal))
            .Select(c => c.IdempotencyKey).ToList();

    /// <summary>The automatic refund of a capture confirmed after the hire was cancelled is declined (D-091).</summary>
    private async Task<(Hire Hire, EscrowPayment Payment)> RefundFailedAsync()
    {
        var hire = await CancelledAtTheDeadlineAsync(FakePaymentOutcome.SucceedButNeverAnswer);
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions { RefundOutcome = FakePaymentOutcome.Decline };
        await RunConfirmationJobAsync();
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync();
        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.RefundFailed);
        payment.NeedsAdmin.ShouldBeTrue();
        return (hire, payment);
    }

    /// <summary>The gateway stays silent about the waiting capture or authorization for PaymentConfirmationMaxDuration (D-086).</summary>
    private async Task<EscrowPayment> TimeOutConfirmationAsync(Hire hire)
    {
        UseConfirmationGateway(statusLookupDown: true);
        await RunConfirmationJobAsync();
        factory.Clock.Advance(Marketplace.PaymentConfirmationMaxDuration);
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync();
        UseGateway();
        var payment = await PaymentAsync(hire);
        payment.NeedsAdmin.ShouldBeTrue();
        return payment;
    }

    /// <summary>Paid, done and approved; the payout never answers, so after PayoutMaxRetries it is Failed with NeedsAdmin.</summary>
    private async Task<(Hire Hire, Payout Payout)> FailedPayoutAsync()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        (await hire.Contractor.PostAsync($"/api/job-contracts/{hire.ContractId}/start-work", null)).EnsureSuccessStatusCode();
        (await hire.Contractor.PostAsync($"/api/job-contracts/{hire.ContractId}/complete-work", null)).EnsureSuccessStatusCode();
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions { PayoutOutcome = FakePaymentOutcome.Unavailable };
        (await hire.Customer.PostAsync($"/api/job-contracts/{hire.ContractId}/approve-work", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // release, first payout call

        for (var retry = 0; retry < Marketplace.PayoutMaxRetries; retry++)
        {
            factory.Clock.Advance(PastRetryDelay);
            await factory.RunDueJobsAsync();
        }

        await factory.DrainOutboxAsync();
        var payout = await factory.WithDbAsync(db => db.Payouts.AsNoTracking().SingleAsync(p => p.JobContractId == hire.ContractId));
        payout.IsWaitingForAdmin.ShouldBeTrue();
        return (hire, payout);
    }
}

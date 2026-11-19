using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Marketplace;
using TaskMarket.Infrastructure.Jobs;
using TaskMarket.Infrastructure.Payments;

namespace TaskMarket.Api.IntegrationTests.Finance;

/// <summary>
/// Second owner review: a capture that never answered waits for confirmation instead of locking the payment (D-086),
/// with an hourly status check (D-092, D-093), a confirmation deadline before the job, an automatic refund when the money
/// turns up after the hire was cancelled (D-091), and the previous hold voided before a new attempt (D-083).
/// </summary>
public sealed partial class PaymentFlowTests
{
    private static readonly TimeSpan Tomorrow = TimeSpan.FromDays(1);

    private MarketplaceOptions Marketplace => factory.Services.GetRequiredService<IOptions<MarketplaceOptions>>().Value;

    [Fact]
    public void Confirmation_settings_have_the_owner_defaults()
    {
        Marketplace.PaymentConfirmationCutoff.ShouldBe(TimeSpan.FromHours(6));
        Marketplace.PaymentConfirmationMaxDuration.ShouldBe(TimeSpan.FromDays(3));
        factory.Services.GetRequiredService<IOptions<PaymentConfirmationOptions>>().Value.Cron.ShouldBe("0 * * * *");
    }

    // ---- After the retries: AwaitingConfirmation, the payment is locked but nobody is blocked by an Admin

    [Fact]
    public async Task After_the_retries_the_capture_waits_for_confirmation_and_P10_does_not_cancel_before_the_deadline()
    {
        var hire = await HireByDirectOfferAsync();
        await RunOutOfCaptureRetriesAsync(hire, FakePaymentOutcome.Unavailable);

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.AwaitingConfirmation);
        payment.NeedsAdmin.ShouldBeFalse();
        payment.ConfirmationStartedAtUtc.ShouldNotBeNull();
        var captureKeys = GatewayCalls(payment).Where(c => c.Operation == FakePaymentGateway.CaptureOperation)
            .Select(c => c.IdempotencyKey).ToList();
        captureKeys.Count.ShouldBe(MaxRetries + 1);
        captureKeys.Distinct().ShouldBe([$"{payment.Id}:capture-1"]);
        (await CountEventsAsync(nameof(EscrowAwaitingConfirmation), payment.Id)).ShouldBe(1);
        AdminAlertsAbout(hire.ContractId).ShouldBeEmpty();

        // The money may already be taken, so a new attempt (new key) is refused while the result is unknown.
        UseConfirmationGateway();
        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.Conflict, "EscrowPayment.PaymentBeingConfirmed");

        // The job is in 7 days, so the end of the payment window does not cancel the hire.
        factory.Clock.Advance(PastPaymentWindow);
        await factory.RunDueJobsAsync(); // P10
        await factory.DrainOutboxAsync();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Assigned);
        var deadline = (await ContractAsync(hire)).ConfirmationDeadline(Marketplace.PaymentConfirmationCutoff);
        factory.Jobs.Scheduled.ShouldContain(j => j.Command.Equals(new CancelHire(hire.ContractId)) && j.RunAtUtc == deadline);
    }

    // ---- Succeeded, hire still active: Funded, and the normal flow continues

    [Fact]
    public async Task Gateway_down_then_back_confirms_the_capture_and_the_contract_is_funded()
    {
        var hire = await HireByDirectOfferAsync();
        await RunOutOfCaptureRetriesAsync(hire, FakePaymentOutcome.SucceedButNeverAnswer);
        var payment = await PaymentAsync(hire);

        UseConfirmationGateway(statusLookupDown: true);
        (await RunConfirmationJobAsync()).ShouldBeGreaterThanOrEqualTo(1);
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.AwaitingConfirmation);

        UseConfirmationGateway();
        factory.Clock.Advance(TimeSpan.FromHours(1));
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync();

        var funded = await PaymentAsync(hire);
        funded.Status.ShouldBe(EscrowPaymentStatus.Funded);
        GatewayCalls(funded).Where(c => c.Operation == FakePaymentGateway.StatusOperation).Select(c => c.IdempotencyKey)
            .ShouldBe([$"{payment.Id}:capture-1", $"{payment.Id}:capture-1"]);
        Charges(funded).ShouldHaveSingleItem(); // the money moved once, although no capture call ever answered
        (await CountEventsAsync(nameof(EscrowFunded), payment.Id)).ShouldBe(1);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);
        factory.Emails.SentTo(await EmailOfAsync(hire.ContractorId)).ShouldContain(m => m.Subject == "TaskMarket: The job is funded");
    }

    // ---- Failed: the payment is unlocked; the new attempt first voids the old hold (D-083)

    [Fact]
    public async Task Confirmed_failure_unlocks_the_payment_and_the_new_attempt_voids_the_old_hold_first()
    {
        var hire = await HireByDirectOfferAsync();
        await RunOutOfCaptureRetriesAsync(hire, FakePaymentOutcome.Unavailable); // nothing was ever taken

        UseConfirmationGateway();
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync();

        var failed = await PaymentAsync(hire);
        failed.Status.ShouldBe(EscrowPaymentStatus.FundingFailed);
        failed.LastFailureCode.ShouldBe(FakePaymentGateway.NotFoundCode);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment); // window still open
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId))
            .ShouldContain(m => m.Subject == "TaskMarket: Your payment did not go through");

        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await factory.DrainOutboxAsync();

        var funded = await PaymentAsync(hire);
        funded.Status.ShouldBe(EscrowPaymentStatus.Funded);
        funded.AuthorizationAttempt.ShouldBe(2);
        var keys = GatewayCalls(funded).Where(c => c.Operation != FakePaymentGateway.CaptureOperation
                                                   && c.Operation != FakePaymentGateway.StatusOperation)
            .Select(c => c.IdempotencyKey).ToList();
        keys.ShouldBe([$"{funded.Id}:authorize-1", $"{funded.Id}:void-1", $"{funded.Id}:authorize-2"]);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);
    }

    // Owner rule "pay again if the hire is still active": once the window has ended the hire is cancelled instead.
    [Fact]
    public async Task Confirmed_failure_after_the_payment_window_cancels_the_hire_and_voids_the_hold()
    {
        var hire = await HireByDirectOfferAsync();
        await RunOutOfCaptureRetriesAsync(hire, FakePaymentOutcome.Unavailable);
        factory.Clock.Advance(PastPaymentWindow);
        await factory.RunDueJobsAsync(); // P10 waits for the deadline

        UseConfirmationGateway();
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync(); // EscrowFundingFailed -> CancelHire -> HireCancelled -> VoidAuthorization

        var contract = await ContractAsync(hire);
        contract.Status.ShouldBe(JobContractStatus.HireCancelled);
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Voided);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Draft);
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId))
            .ShouldNotContain(m => m.Subject == "TaskMarket: Your payment did not go through");
    }

    // ---- The deadline: the job is tomorrow and the gateway never answers

    [Fact]
    public async Task Job_tomorrow_and_the_gateway_never_answers_cancels_at_the_deadline_then_alerts_Admins_after_3_days()
    {
        var hire = await HireByDirectOfferAsync(Tomorrow);
        await RunOutOfCaptureRetriesAsync(hire, FakePaymentOutcome.Unavailable);
        UseConfirmationGateway(statusLookupDown: true);
        var contract = await ContractAsync(hire);
        var deadline = contract.ConfirmationDeadline(Marketplace.PaymentConfirmationCutoff);
        deadline.ShouldBeLessThan(contract.PaymentDueAtUtc); // the deadline comes before the window ends

        await RunConfirmationJobAsync();
        factory.Clock.Advance(deadline - factory.Clock.UtcNow - TimeSpan.FromMinutes(1));
        await factory.RunDueJobsAsync();
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment); // one minute before the deadline

        factory.Clock.Advance(TimeSpan.FromMinutes(2));
        await factory.RunDueJobsAsync(); // CancelHire at the deadline
        await factory.DrainOutboxAsync();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
        (await CountEventsAsync(nameof(HireCancelled), hire.ContractId)).ShouldBe(1);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Draft);
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId)).ShouldContain(m => m.Subject == "TaskMarket: Your job will not happen");
        factory.Emails.SentTo(await EmailOfAsync(hire.ContractorId)).ShouldContain(m => m.Subject == "TaskMarket: A job will not happen");
        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.AwaitingConfirmation); // not voided: the money may be taken

        // The checks go on after the cancellation, until PaymentConfirmationMaxDuration.
        var checksBefore = StatusChecks(payment);
        await RunConfirmationJobAsync();
        StatusChecks(payment).ShouldBe(checksBefore + 1);
        AdminAlertsAbout(hire.ContractId).ShouldBeEmpty();

        factory.Clock.Advance(Marketplace.PaymentConfirmationMaxDuration);
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync();

        var timedOut = await PaymentAsync(hire);
        timedOut.NeedsAdmin.ShouldBeTrue();
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain(nameof(PaymentProblemKind.CaptureUnconfirmed));
        var checksAtTimeout = StatusChecks(payment);
        await RunConfirmationJobAsync();
        StatusChecks(payment).ShouldBe(checksAtTimeout); // no more checks
    }

    // ---- Succeeded after the hire was cancelled: automatic refund (D-091)

    [Fact]
    public async Task A_capture_confirmed_after_the_hire_was_cancelled_is_refunded_automatically()
    {
        var hire = await CancelledAtTheDeadlineAsync(FakePaymentOutcome.SucceedButNeverAnswer);

        UseConfirmationGateway();
        await RunConfirmationJobAsync();
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Refunding);
        await factory.RunDueJobsAsync(); // RefundEscrowInFull
        await factory.DrainOutboxAsync();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        payment.RefundedAtUtc.ShouldNotBeNull();
        factory.PaymentGateway.Applied.Where(c => c.IdempotencyKey.StartsWith($"{payment.Id}:", StringComparison.Ordinal))
            .Select(c => (c.Operation, c.Amount))
            .ShouldBe([
                (FakePaymentGateway.AuthorizeOperation, Price),
                (FakePaymentGateway.CaptureOperation, Price),
                (FakePaymentGateway.RefundOperation, Price),
            ]);
        (await CountEventsAsync(nameof(EscrowRefunded), payment.Id)).ShouldBe(1);
        (await CountEventsAsync(nameof(EscrowFunded), payment.Id)).ShouldBe(0); // never funded: the hire is gone
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId)).ShouldContain(m => m.Subject == "TaskMarket: Your payment was refunded");

        (await SendAsync(new RefundEscrowInFull(payment.Id))).IsError.ShouldBeFalse(); // running it again refunds nothing
        factory.PaymentGateway.Calls.Count(c => c.IdempotencyKey == $"{payment.Id}:refund-1").ShouldBe(1);
    }

    [Fact]
    public async Task A_failed_automatic_refund_alerts_Admins()
    {
        var hire = await CancelledAtTheDeadlineAsync(FakePaymentOutcome.SucceedButNeverAnswer);

        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions { RefundOutcome = FakePaymentOutcome.Decline };
        await RunConfirmationJobAsync();
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.RefundFailed);
        payment.NeedsAdmin.ShouldBeTrue();
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain(nameof(PaymentProblemKind.RefundFailed));
    }

    // ---- Failed after the hire was cancelled: the hold is released

    [Fact]
    public async Task A_capture_confirmed_as_failed_after_the_hire_was_cancelled_voids_the_hold()
    {
        var hire = await CancelledAtTheDeadlineAsync(FakePaymentOutcome.Unavailable);

        UseConfirmationGateway();
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync(); // EscrowFundingFailed -> VoidAuthorization

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Voided);
        GatewayCalls(payment).ShouldContain(c => c.IdempotencyKey == $"{payment.Id}:void-1");
        Charges(payment).ShouldBeEmpty();
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId))
            .ShouldNotContain(m => m.Subject == "TaskMarket: Your payment did not go through");
    }

    [Fact]
    public async Task ConfirmEscrowCapture_does_nothing_once_the_payment_is_settled()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var payment = await PaymentAsync(hire);

        (await SendAsync(new ConfirmEscrowCapture(payment.Id))).IsError.ShouldBeFalse();

        StatusChecks(payment).ShouldBe(0);
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Funded);
    }

    // ---- D-083: a new attempt after a declined capture voids the previous hold first

    [Fact]
    public async Task A_new_attempt_after_a_declined_capture_voids_the_previous_hold_before_authorizing()
    {
        var hire = await HireByDirectOfferAsync();
        UseConfirmationGateway(capture: FakePaymentOutcome.Decline);
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // declined capture, the hold of attempt 1 remains

        UseConfirmationGateway();
        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var payment = await PaymentAsync(hire);
        GatewayCalls(payment).Where(c => c.Operation != FakePaymentGateway.CaptureOperation).Select(c => c.IdempotencyKey)
            .ShouldBe([$"{payment.Id}:authorize-1", $"{payment.Id}:void-1", $"{payment.Id}:authorize-2"]);
        (await CountEventsAsync(nameof(AuthorizationVoided), payment.Id)).ShouldBe(1);
        ActiveHolds(payment).ShouldBe(1); // never two holds on the card
    }

    [Fact]
    public async Task A_new_attempt_waits_when_the_previous_hold_cannot_be_voided()
    {
        var hire = await HireByDirectOfferAsync();
        UseConfirmationGateway(capture: FakePaymentOutcome.Decline);
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        UseConfirmationGateway();

        factory.TestGateway.VoidOutcome = FakePaymentOutcome.Unavailable;
        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.ServiceUnavailable, "EscrowPayment.GatewayUnavailable");

        factory.TestGateway.VoidOutcome = FakePaymentOutcome.Decline;
        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.Conflict, "EscrowPayment.PreviousHoldNotReleased");
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain(nameof(PaymentProblemKind.VoidFailed));

        var payment = await PaymentAsync(hire);
        payment.AuthorizationAttempt.ShouldBe(1);
        GatewayCalls(payment).ShouldNotContain(c => c.IdempotencyKey == $"{payment.Id}:authorize-2");

        factory.TestGateway.VoidOutcome = null;
        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PaymentAsync(hire)).AuthorizationAttempt.ShouldBe(2);
    }

    // ---- Helpers

    private void UseConfirmationGateway(FakePaymentOutcome capture = FakePaymentOutcome.Succeed, bool statusLookupDown = false) =>
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions { CaptureOutcome = capture, StatusLookupDown = statusLookupDown };

    /// <summary>Authorizes, then lets every automatic capture retry go unanswered (about an hour of fake time).</summary>
    private async Task RunOutOfCaptureRetriesAsync(Hire hire, FakePaymentOutcome capture)
    {
        UseConfirmationGateway(capture);
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // first capture call

        for (var retry = 1; retry <= MaxRetries; retry++)
        {
            factory.Clock.Advance(PastRetryDelay);
            await factory.RunDueJobsAsync();
        }

        await factory.DrainOutboxAsync(); // EscrowAwaitingConfirmation -> CancelHire waits for the deadline
    }

    /// <summary>A hire for tomorrow whose capture never answered, cancelled at the deadline while the gateway was down.</summary>
    private async Task<Hire> CancelledAtTheDeadlineAsync(FakePaymentOutcome capture)
    {
        var hire = await HireByDirectOfferAsync(Tomorrow);
        await RunOutOfCaptureRetriesAsync(hire, capture);
        UseConfirmationGateway(statusLookupDown: true);
        await RunConfirmationJobAsync();

        var deadline = (await ContractAsync(hire)).ConfirmationDeadline(Marketplace.PaymentConfirmationCutoff);
        factory.Clock.Advance(deadline - factory.Clock.UtcNow + TimeSpan.FromMinutes(1));
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync();
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
        return hire;
    }

    private Task<int> RunConfirmationJobAsync() =>
        factory.WithScopeAsync(sp => sp.GetRequiredService<PaymentConfirmationJob>().RunAsync(CancellationToken.None));

    private int StatusChecks(EscrowPayment payment) =>
        factory.PaymentGateway.Calls.Count(c => c.Operation == FakePaymentGateway.StatusOperation
                                                && c.IdempotencyKey.StartsWith($"{payment.Id}:", StringComparison.Ordinal));

    private int ActiveHolds(EscrowPayment payment)
    {
        var applied = factory.PaymentGateway.Applied.Where(c => c.IdempotencyKey.StartsWith($"{payment.Id}:", StringComparison.Ordinal)).ToList();
        return applied.Count(c => c.Operation == FakePaymentGateway.AuthorizeOperation)
               - applied.Count(c => c.Operation == FakePaymentGateway.VoidOperation);
    }
}

using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Marketplace;
using TaskMarket.Infrastructure.Payments;

namespace TaskMarket.Api.IntegrationTests.Finance;

/// <summary>
/// Third owner review (D-094): an authorization that never answered is handled like a capture. The customer's retry and
/// the hourly job ask the gateway about the authorization's key: granted → the hold is voided and a new attempt may start;
/// not granted → a new attempt may start; unknown → 503 and the same deadlines as D-086.
/// </summary>
public sealed partial class PaymentFlowTests
{
    // ---- The customer's retry asks first

    [Fact]
    public async Task Retry_after_an_unanswered_authorization_that_was_granted_voids_that_hold_before_the_new_attempt()
    {
        var hire = await HireByDirectOfferAsync();
        UseAuthorizeGateway(FakePaymentOutcome.SucceedButNeverAnswer);
        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.ServiceUnavailable, "EscrowPayment.GatewayUnavailable");

        UseAuthorizeGateway(FakePaymentOutcome.Succeed);
        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var payment = await PaymentAsync(hire);
        payment.AuthorizationAttempt.ShouldBe(2);
        payment.Status.ShouldBe(EscrowPaymentStatus.Authorized);
        GatewayCalls(payment).Select(c => (c.Operation, c.IdempotencyKey)).ShouldBe(
        [
            (FakePaymentGateway.AuthorizeOperation, $"{payment.Id}:authorize-1"),
            (FakePaymentGateway.StatusOperation, $"{payment.Id}:authorize-1"),
            (FakePaymentGateway.VoidOperation, $"{payment.Id}:void-1"),
            (FakePaymentGateway.AuthorizeOperation, $"{payment.Id}:authorize-2"),
        ]);
        ActiveHolds(payment).ShouldBe(1); // never two holds on the card
        (await CountEventsAsync(nameof(AuthorizationVoided), payment.Id)).ShouldBe(1);

        await factory.DrainOutboxAsync();
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Funded);
    }

    [Fact]
    public async Task Retry_while_the_gateway_cannot_tell_returns_503_and_starts_nothing()
    {
        var hire = await HireByDirectOfferAsync();
        UseAuthorizeGateway(FakePaymentOutcome.SucceedButNeverAnswer);
        await AuthorizeAsync(hire);

        UseAuthorizeGateway(FakePaymentOutcome.Succeed, statusLookupDown: true);
        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.ServiceUnavailable, "EscrowPayment.GatewayUnavailable");

        var payment = await PaymentAsync(hire);
        payment.AuthorizationAttempt.ShouldBe(1);
        payment.IsAuthorizationUnconfirmed.ShouldBeTrue();
        GatewayCalls(payment).ShouldNotContain(c => c.IdempotencyKey == $"{payment.Id}:authorize-2");
        GatewayCalls(payment).ShouldNotContain(c => c.Operation == FakePaymentGateway.VoidOperation);
    }

    // ---- The hourly job asks too

    [Fact]
    public async Task Gateway_down_then_back_the_job_finds_the_hold_voids_it_and_the_customer_can_pay_again()
    {
        var hire = await HireByDirectOfferAsync();
        UseAuthorizeGateway(FakePaymentOutcome.SucceedButNeverAnswer);
        await AuthorizeAsync(hire);
        await factory.DrainOutboxAsync(); // EscrowAwaitingConfirmation -> CancelHire waits for the deadline

        UseAuthorizeGateway(FakePaymentOutcome.Succeed, statusLookupDown: true);
        await RunConfirmationJobAsync();
        (await PaymentAsync(hire)).IsAuthorizationUnconfirmed.ShouldBeTrue();

        UseAuthorizeGateway(FakePaymentOutcome.Succeed);
        factory.Clock.Advance(TimeSpan.FromHours(1));
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync();

        var unlocked = await PaymentAsync(hire);
        unlocked.Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        unlocked.LastFailureCode.ShouldBe(EscrowPayment.AuthorizationConfirmedLateCode);
        unlocked.HasHoldToVoidBeforeNewAttempt.ShouldBeFalse(); // the job already voided it
        ActiveHolds(unlocked).ShouldBe(0);
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId))
            .ShouldContain(m => m.Subject == "TaskMarket: Your payment did not go through");
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment);

        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var paid = await PaymentAsync(hire);
        GatewayCalls(paid).Where(c => c.Operation == FakePaymentGateway.VoidOperation).ShouldHaveSingleItem(); // not voided twice
        paid.AuthorizationAttempt.ShouldBe(2);
    }

    [Fact]
    public async Task The_job_finds_an_unanswered_authorization_never_happened_and_unlocks_the_payment()
    {
        var hire = await HireByDirectOfferAsync();
        UseAuthorizeGateway(FakePaymentOutcome.Unavailable); // nothing is ever carried out
        await AuthorizeAsync(hire);
        await factory.DrainOutboxAsync();

        UseAuthorizeGateway(FakePaymentOutcome.Succeed);
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        payment.LastFailureCode.ShouldBe(FakePaymentGateway.NotFoundCode);
        GatewayCalls(payment).ShouldNotContain(c => c.Operation == FakePaymentGateway.VoidOperation);
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId))
            .ShouldContain(m => m.Subject == "TaskMarket: Your payment did not go through");
        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- The same deadlines as D-086

    [Fact]
    public async Task P10_does_not_cancel_before_the_deadline_while_an_authorization_waits_for_confirmation()
    {
        var hire = await HireByDirectOfferAsync();
        UseAuthorizeGateway(FakePaymentOutcome.Unavailable);
        await AuthorizeAsync(hire);
        await factory.DrainOutboxAsync();

        factory.Clock.Advance(PastPaymentWindow);
        await factory.RunDueJobsAsync(); // P10
        await factory.DrainOutboxAsync();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment);
        var deadline = (await ContractAsync(hire)).ConfirmationDeadline(Marketplace.PaymentConfirmationCutoff);
        factory.Jobs.Scheduled.ShouldContain(j => j.Command.Equals(new CancelHire(hire.ContractId)) && j.RunAtUtc == deadline);
    }

    [Fact]
    public async Task Job_tomorrow_and_the_authorization_never_answers_cancels_at_the_deadline_then_alerts_Admins_after_3_days()
    {
        var hire = await HireByDirectOfferAsync(Tomorrow);
        UseAuthorizeGateway(FakePaymentOutcome.Unavailable, statusLookupDown: true);
        await AuthorizeAsync(hire);
        await factory.DrainOutboxAsync();
        var deadline = (await ContractAsync(hire)).ConfirmationDeadline(Marketplace.PaymentConfirmationCutoff);

        factory.Clock.Advance(deadline - factory.Clock.UtcNow - TimeSpan.FromMinutes(1));
        await RunConfirmationJobAsync();
        await factory.RunDueJobsAsync();
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment);

        factory.Clock.Advance(TimeSpan.FromMinutes(2));
        await factory.RunDueJobsAsync(); // CancelHire at the deadline
        await factory.DrainOutboxAsync();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Draft);
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId)).ShouldContain(m => m.Subject == "TaskMarket: Your job will not happen");
        factory.Emails.SentTo(await EmailOfAsync(hire.ContractorId)).ShouldContain(m => m.Subject == "TaskMarket: A job will not happen");
        var payment = await PaymentAsync(hire);
        payment.IsAuthorizationUnconfirmed.ShouldBeTrue(); // not failed at once any more
        AdminAlertsAbout(hire.ContractId).ShouldBeEmpty();

        var checksBefore = StatusChecks(payment);
        await RunConfirmationJobAsync(); // still asking after the cancellation
        StatusChecks(payment).ShouldBe(checksBefore + 1);

        factory.Clock.Advance(Marketplace.PaymentConfirmationMaxDuration);
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync();

        (await PaymentAsync(hire)).NeedsAdmin.ShouldBeTrue();
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain(nameof(PaymentProblemKind.CaptureUnconfirmed));
        var checksAtTimeout = StatusChecks(payment);
        await RunConfirmationJobAsync();
        StatusChecks(payment).ShouldBe(checksAtTimeout);
    }

    [Fact]
    public async Task A_hold_found_after_the_hire_was_cancelled_is_voided()
    {
        var hire = await HireByDirectOfferAsync(Tomorrow);
        UseAuthorizeGateway(FakePaymentOutcome.SucceedButNeverAnswer, statusLookupDown: true);
        await AuthorizeAsync(hire);
        await factory.DrainOutboxAsync();
        var deadline = (await ContractAsync(hire)).ConfirmationDeadline(Marketplace.PaymentConfirmationCutoff);
        factory.Clock.Advance(deadline - factory.Clock.UtcNow + TimeSpan.FromMinutes(1));
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync(); // cancelled; VoidAuthorization leaves the unconfirmed authorization alone
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);

        UseAuthorizeGateway(FakePaymentOutcome.Succeed);
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        payment.GatewayAuthorizationReference.ShouldBeNull();
        ActiveHolds(payment).ShouldBe(0);
        GatewayCalls(payment).Where(c => c.Operation == FakePaymentGateway.VoidOperation).ShouldHaveSingleItem()
            .IdempotencyKey.ShouldBe($"{payment.Id}:void-1");
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId))
            .ShouldNotContain(m => m.Subject == "TaskMarket: Your payment did not go through");
    }

    // Approved D-086 rule: a failure confirmed after the window has ended cancels the hire at once.
    [Fact]
    public async Task An_authorization_found_failed_after_the_payment_window_cancels_the_hire()
    {
        var hire = await HireByDirectOfferAsync();
        UseAuthorizeGateway(FakePaymentOutcome.Unavailable);
        await AuthorizeAsync(hire);
        await factory.DrainOutboxAsync();
        factory.Clock.Advance(PastPaymentWindow);
        await factory.RunDueJobsAsync(); // P10 waits for the deadline

        UseAuthorizeGateway(FakePaymentOutcome.Succeed);
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync(); // PaymentAuthorizationFailed (ConfirmedLater) -> CancelHire

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Draft);
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId))
            .ShouldNotContain(m => m.Subject == "TaskMarket: Your payment did not go through");
    }

    // An authorization left in flight (for example the API stopped mid-call) is picked up once it is older than the grace period.
    [Fact]
    public async Task An_authorization_left_in_flight_is_checked_after_the_grace_period()
    {
        var hire = await HireByDirectOfferAsync();
        UseAuthorizeGateway(FakePaymentOutcome.Unavailable);
        await AuthorizeAsync(hire);
        var payment = await PaymentAsync(hire);
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE EscrowPayments SET ConfirmationStartedAtUtc = NULL WHERE Id = {payment.Id}")); // as if the answer never came back

        UseAuthorizeGateway(FakePaymentOutcome.Succeed);
        await RunConfirmationJobAsync();
        StatusChecks(payment).ShouldBe(0); // may still be in flight

        var grace = factory.Services.GetRequiredService<IOptions<PaymentReconciliationOptions>>().Value.GracePeriod;
        factory.Clock.Advance(grace + TimeSpan.FromMinutes(1));
        await RunConfirmationJobAsync();
        await factory.DrainOutboxAsync();

        StatusChecks(payment).ShouldBe(1);
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.AuthorizationFailed);
        // One from the 503, which the simulated crash erased, and one when the job marked it again.
        (await CountEventsAsync(nameof(EscrowAwaitingConfirmation), payment.Id)).ShouldBe(2);
    }

    [Fact]
    public async Task ConfirmEscrowAuthorization_does_nothing_once_the_authorization_is_settled()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        var payment = await PaymentAsync(hire);

        (await SendAsync(new ConfirmEscrowAuthorization(payment.Id))).IsError.ShouldBeFalse();

        StatusChecks(payment).ShouldBe(0);
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Authorized);
    }

    private void UseAuthorizeGateway(FakePaymentOutcome authorize, bool statusLookupDown = false) =>
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions
        {
            AuthorizeOutcome = authorize,
            StatusLookupDown = statusLookupDown,
        };
}

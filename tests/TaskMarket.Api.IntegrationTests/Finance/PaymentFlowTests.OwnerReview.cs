using System.Net;
using ErrorOr;
using Mediator;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaskMarket.Api.IntegrationTests.Infrastructure;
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
/// Changes from the owner's review of Phase 3a: capture retry limit with one idempotency key (D-073), the contract's own
/// Funded status (D-079, D-089), voiding the authorization of a cancelled hire (D-083) and the daily reconciliation (D-087).
/// </summary>
public sealed partial class PaymentFlowTests
{
    private const string AdminAlertSubject = "TaskMarket: Payment needs attention";

    private int MaxRetries => factory.Services.GetRequiredService<IOptions<MarketplaceOptions>>().Value.PaymentMaxRetries;

    // ---- D-073: automatic capture retries reuse the same key, so money is taken once

    [Fact]
    public void PaymentMaxRetries_is_30_by_default()
    {
        MaxRetries.ShouldBe(30);
    }

    [Fact]
    public async Task A_capture_whose_response_was_lost_is_retried_with_the_same_key_and_charges_only_once()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(capture: FakePaymentOutcome.SucceedButResponseLost);
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();

        await factory.DrainOutboxAsync(); // P11: the provider charges, the answer is lost
        var unknown = await PaymentAsync(hire);
        unknown.Status.ShouldBe(EscrowPaymentStatus.Capturing);
        unknown.GatewayRetryCount.ShouldBe(1);

        factory.Clock.Advance(PastRetryDelay);
        await factory.RunDueJobsAsync(); // the automatic retry
        await factory.DrainOutboxAsync();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Funded);
        var captureCalls = GatewayCalls(payment).Where(c => c.Operation == FakePaymentGateway.CaptureOperation).ToList();
        captureCalls.Count.ShouldBe(2);
        captureCalls.Select(c => c.IdempotencyKey).Distinct().ShouldBe([$"{payment.Id}:capture-1"]);
        Charges(payment).ShouldHaveSingleItem().Amount.ShouldBe(Price); // the money moved once
        (await CountEventsAsync(nameof(EscrowFunded), payment.Id)).ShouldBe(1);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);
    }

    [Fact]
    public async Task Capture_retries_stop_after_PaymentMaxRetries_then_Admins_are_alerted_and_P10_cancels_the_hire()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(capture: FakePaymentOutcome.Unavailable);
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // first capture call

        for (var retry = 1; retry <= MaxRetries; retry++)
        {
            factory.Clock.Advance(PastRetryDelay);
            await factory.RunDueJobsAsync();
        }

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.FundingFailed);
        payment.NeedsAdmin.ShouldBeTrue();
        payment.LastFailureCode.ShouldBe(EscrowPayment.CaptureOutcomeUnknownCode);
        var captureKeys = GatewayCalls(payment).Where(c => c.Operation == FakePaymentGateway.CaptureOperation)
            .Select(c => c.IdempotencyKey).ToList();
        captureKeys.Count.ShouldBe(MaxRetries + 1);
        captureKeys.Distinct().ShouldBe([$"{payment.Id}:capture-1"]);
        factory.Jobs.Scheduled.ShouldNotContain(j => j.Command.Equals(new CaptureEscrowFunds(payment.Id, hire.ContractId, 1)));

        await factory.DrainOutboxAsync();
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain(nameof(PaymentProblemKind.CaptureOutcomeUnknown));
        factory.Emails.SentTo(await EmailOfAsync(hire.CustomerId))
            .ShouldContain(m => m.Subject == "TaskMarket: We could not confirm your payment");

        // A new attempt would use a new key and could charge twice: refused until an Admin has checked.
        UseGateway();
        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.Conflict, "EscrowPayment.PaymentUnderReview");

        factory.Clock.Advance(PastPaymentWindow);
        await factory.RunDueJobsAsync(); // P10
        await factory.DrainOutboxAsync();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
        (await TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Draft);
        var after = await PaymentAsync(hire);
        after.Status.ShouldBe(EscrowPaymentStatus.FundingFailed); // not voided: the capture may have taken the money
        GatewayCalls(after).ShouldNotContain(c => c.Operation == FakePaymentGateway.VoidOperation);
        Charges(after).ShouldBeEmpty();
    }

    // ---- D-079 and D-089: MarkContractFunded copies the escrow state, after checking it

    [Fact]
    public async Task MarkContractFunded_twice_marks_the_contract_once()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var payment = await PaymentAsync(hire);

        (await SendAsync(new MarkContractFunded(hire.ContractId, payment.Id))).IsError.ShouldBeFalse();

        (await CountEventsAsync(nameof(ContractMarkedFunded), hire.ContractId)).ShouldBe(1);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);
    }

    [Fact]
    public async Task MarkContractFunded_refuses_the_escrow_of_another_contract_and_alerts_Admins()
    {
        var hire = await HireByDirectOfferAsync();
        var other = await HireByDirectOfferAsync();
        (await AuthorizeAsync(other)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var otherPayment = await PaymentAsync(other);

        (await SendAsync(new MarkContractFunded(hire.ContractId, otherPayment.Id))).IsError.ShouldBeFalse();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment);
        (await CountEventsAsync(nameof(ContractMarkedFunded), hire.ContractId)).ShouldBe(0);
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain(nameof(PaymentProblemKind.FundingCheckRefused));
    }

    [Fact]
    public async Task MarkContractFunded_refuses_a_captured_amount_that_differs_from_the_price_and_alerts_Admins()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode(); // P11 has not run yet
        var authorized = await PaymentAsync(hire);
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE EscrowPayments SET Amount = {Price - 1} WHERE Id = {authorized.Id}"));

        await factory.DrainOutboxAsync(); // captures the wrong amount, then the policy refuses to copy it

        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Funded);
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment);
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain("does not equal the contract price");
    }

    [Fact]
    public async Task MarkContractFunded_refuses_an_escrow_that_is_not_funded_yet()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode(); // authorized, not captured
        var payment = await PaymentAsync(hire);

        (await SendAsync(new MarkContractFunded(hire.ContractId, payment.Id))).IsError.ShouldBeFalse();

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.AwaitingPayment);
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain("not funded");

        await factory.DrainOutboxAsync(); // the real capture, then the real copy
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);
    }

    [Fact]
    public void No_API_endpoint_can_set_a_contract_to_Funded()
    {
        var writeRoutes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Any(m => m != "GET") == true)
            .Select(e => e.RoutePattern.RawText ?? string.Empty)
            .ToList();

        writeRoutes.ShouldNotBeEmpty();
        writeRoutes.ShouldNotContain(r => r.Contains("fund", StringComparison.OrdinalIgnoreCase));
        writeRoutes.Where(r => r.Contains("job-contracts", StringComparison.OrdinalIgnoreCase))
            .ShouldBe(["api/job-contracts/{id:guid}/authorize-payment"], ignoreOrder: true);
    }

    // ---- D-083: VoidAuthorization releases the hold of a cancelled hire

    [Fact]
    public async Task Cancelled_hire_with_an_authorization_is_voided_once()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        factory.Clock.Advance(PastPaymentWindow);
        (await SendAsync(new CancelHire(hire.ContractId))).IsError.ShouldBeFalse();

        await factory.DrainOutboxAsync();
        (await SendAsync(new VoidAuthorization(hire.ContractId))).IsError.ShouldBeFalse(); // running it twice is harmless

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Voided);
        payment.VoidedAtUtc.ShouldNotBeNull();
        GatewayCalls(payment).Where(c => c.Operation == FakePaymentGateway.VoidOperation).Select(c => c.IdempotencyKey)
            .ShouldBe([$"{payment.Id}:void-1"]);
        (await CountEventsAsync(nameof(AuthorizationVoided), payment.Id)).ShouldBe(1);
        await ShouldBeProblemAsync(await AuthorizeAsync(hire), HttpStatusCode.Conflict, "JobContract.NotAwaitingPayment");
    }

    [Fact]
    public async Task VoidAuthorization_does_nothing_while_the_hire_is_not_cancelled()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();

        (await SendAsync(new VoidAuthorization(hire.ContractId))).IsError.ShouldBeFalse();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Authorized);
        GatewayCalls(payment).ShouldNotContain(c => c.Operation == FakePaymentGateway.VoidOperation);
    }

    [Fact]
    public async Task VoidAuthorization_without_any_payment_does_nothing()
    {
        var hire = await HireByDirectOfferAsync();
        factory.Clock.Advance(PastPaymentWindow);
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync(); // P10 cancels, the void policy finds no escrow

        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.HireCancelled);
        (await factory.WithDbAsync(db => db.EscrowPayments.AnyAsync(p => p.JobContractId == hire.ContractId))).ShouldBeFalse();
        AdminAlertsAbout(hire.ContractId).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_declined_void_alerts_Admins()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        factory.TestGateway.VoidOutcome = FakePaymentOutcome.Decline;
        factory.Clock.Advance(PastPaymentWindow);
        await SendAsync(new CancelHire(hire.ContractId));

        await factory.DrainOutboxAsync(); // VoidAuthorization, then the alert

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.VoidFailed);
        payment.NeedsAdmin.ShouldBeTrue();
        payment.LastFailureCode.ShouldBe(TestPaymentGateway.VoidDeclinedCode);
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain(nameof(PaymentProblemKind.VoidFailed));
    }

    [Fact]
    public async Task An_unanswered_void_is_retried_with_the_same_key_then_alerts_Admins()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        factory.TestGateway.VoidOutcome = FakePaymentOutcome.Unavailable;
        factory.Clock.Advance(PastPaymentWindow);
        await SendAsync(new CancelHire(hire.ContractId));
        await factory.DrainOutboxAsync();

        for (var retry = 1; retry <= MaxRetries; retry++)
        {
            factory.Clock.Advance(PastRetryDelay);
            await factory.RunDueJobsAsync();
        }

        await factory.DrainOutboxAsync();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.VoidFailed);
        payment.LastFailureCode.ShouldBe(EscrowPayment.VoidOutcomeUnknownCode);
        var voidKeys = factory.TestGateway.OverriddenVoidKeys.Where(k => k.StartsWith($"{payment.Id}:", StringComparison.Ordinal)).ToList();
        voidKeys.Count.ShouldBe(MaxRetries + 1);
        voidKeys.Distinct().ShouldBe([$"{payment.Id}:void-1"]);
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem();
    }

    // No reference exists for an authorization that never got an answer, so nothing can be voided: Admins are told.
    [Fact]
    public async Task Hire_cancelled_while_the_authorization_outcome_is_unknown_alerts_Admins()
    {
        var hire = await HireByDirectOfferAsync();
        UseGateway(authorize: FakePaymentOutcome.Unavailable);
        (await AuthorizeAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        factory.Clock.Advance(PastPaymentWindow);
        await SendAsync(new CancelHire(hire.ContractId));

        await factory.DrainOutboxAsync();

        var payment = await PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.VoidFailed);
        payment.LastFailureCode.ShouldBe(EscrowPayment.AuthorizationOutcomeUnknownCode);
        GatewayCalls(payment).ShouldNotContain(c => c.Operation == FakePaymentGateway.VoidOperation);
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem();
    }

    // ---- D-087: daily reconciliation

    [Fact]
    public async Task Reconciliation_reports_every_disagreement_between_contract_and_escrow_to_Admins()
    {
        var clean = await FundedHireAsync();
        var escrowOnly = await FundedHireAsync();
        var contractOnly = await FundedHireAsync();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE JobContracts SET Status = 'AwaitingPayment' WHERE Id = {escrowOnly.ContractId}"));
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE EscrowPayments SET Status = 'Authorized' WHERE JobContractId = {contractOnly.ContractId}"));

        var stuck = await HireByDirectOfferAsync();
        UseGateway(capture: FakePaymentOutcome.Unavailable);
        (await AuthorizeAsync(stuck)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // Capturing; its retry job is never run, as if it was lost
        UseGateway();

        var tooEarly = await ReconcileAsync();
        AdminAlertsAbout(escrowOnly.ContractId).ShouldBeEmpty(); // within the grace period
        AdminAlertsAbout(stuck.ContractId).ShouldBeEmpty();
        AdminAlertsAbout(contractOnly.ContractId).ShouldHaveSingleItem(); // a Funded contract needs a Funded escrow at once
        tooEarly.IsError.ShouldBeFalse();

        var grace = factory.Services.GetRequiredService<IOptions<PaymentReconciliationOptions>>().Value.GracePeriod;
        factory.Clock.Advance(grace + TimeSpan.FromMinutes(1));
        var found = await ReconcileAsync();

        found.Value.ShouldBeGreaterThanOrEqualTo(3);
        var alert = factory.Emails.SentTo(TaskMarketApiFactory.AdminEmail).Last(m => m.Subject == AdminAlertSubject).TextBody;
        alert.ShouldContain($"contract {escrowOnly.ContractId}");
        alert.ShouldContain($"contract {contractOnly.ContractId}");
        alert.ShouldContain($"contract {stuck.ContractId}");
        alert.ShouldNotContain(clean.ContractId.ToString());
        alert.ShouldContain(nameof(PaymentProblemKind.ReconciliationMismatch));
    }

    // ---- Helpers

    private async Task<Hire> FundedHireAsync()
    {
        var hire = await HireByDirectOfferAsync();
        (await AuthorizeAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        (await ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);
        return hire;
    }

    private List<FakePaymentCall> Charges(EscrowPayment payment) =>
        factory.PaymentGateway.Applied
            .Where(c => c.Operation == FakePaymentGateway.CaptureOperation
                        && c.IdempotencyKey.StartsWith($"{payment.Id}:", StringComparison.Ordinal))
            .ToList();

    private List<EmailMessage> AdminAlertsAbout(Guid contractId) =>
        factory.Emails.SentTo(TaskMarketApiFactory.AdminEmail)
            .Where(m => m.Subject == AdminAlertSubject && m.TextBody.Contains($"contract {contractId}", StringComparison.Ordinal))
            .ToList();

    private Task<ErrorOr<int>> ReconcileAsync() =>
        factory.WithScopeAsync(async sp => await sp.GetRequiredService<ISender>().Send(new ReconcileEscrowFunding()));
}

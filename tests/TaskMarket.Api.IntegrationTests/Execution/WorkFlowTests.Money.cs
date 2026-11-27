using System.Net;
using System.Net.Http.Json;
using ErrorOr;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Infrastructure.Payments;

namespace TaskMarket.Api.IntegrationTests.Execution;

/// <summary>Release (2.24), payout (2.25), reviews (2.26, 2.27) and the daily reconciliation for Phase 3b.</summary>
public sealed partial class WorkFlowTests
{
    // ---- D. Release reads the escrow, not the contract (D-089, D-098)

    [Fact]
    public async Task D_Release_sent_twice_releases_once()
    {
        var hire = await ApprovedHireAsync();
        var escrow = await PaymentAsync(hire);
        escrow.Status.ShouldBe(EscrowPaymentStatus.Released);

        (await SendAsync(new ReleaseEscrowFunds(hire.ContractId))).IsError.ShouldBeFalse();
        await factory.DrainOutboxAsync();

        (await CountEventsAsync(nameof(EscrowReleased), hire.ContractId)).ShouldBe(1);
        (await PaymentAsync(hire)).ReleasedAtUtc.ShouldBe(escrow.ReleasedAtUtc);
        PayoutsApplied(escrow.Id).ShouldHaveSingleItem();
        AdminAlertsAbout(hire.ContractId).ShouldBeEmpty();
    }

    [Fact]
    public async Task D_Release_is_refused_when_the_escrow_does_not_hold_the_contract_price_and_Admins_are_alerted()
    {
        var hire = await StartedHireAsync();
        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE EscrowPayments SET Amount = 99 WHERE JobContractId = {hire.ContractId}"));

        (await ApproveAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // P19 -> ReleaseEscrowFunds refuses

        var escrow = await PaymentAsync(hire);
        escrow.Status.ShouldBe(EscrowPaymentStatus.Funded);
        (await CountEventsAsync(nameof(EscrowReleased), hire.ContractId)).ShouldBe(0);
        (await factory.WithDbAsync(db => db.Payouts.AnyAsync(p => p.JobContractId == hire.ContractId))).ShouldBeFalse();
        PayoutCalls(escrow.Id).ShouldBeEmpty();
        var alert = AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody;
        alert.ShouldContain(nameof(PaymentProblemKind.ReleaseRefused));
        alert.ShouldContain("does not equal the contract price");
    }

    [Fact]
    public async Task D_Release_does_nothing_for_a_contract_whose_work_is_not_approved()
    {
        var hire = await StartedHireAsync();

        (await SendAsync(new ReleaseEscrowFunds(hire.ContractId))).IsError.ShouldBeFalse();

        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Funded);
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain("not approved");
    }

    [Fact]
    public async Task D_A_released_escrow_cannot_be_paid_again()
    {
        var hire = await ApprovedHireAsync();

        var again = await hire.Customer.PostAsJsonAsync($"/api/job-contracts/{hire.ContractId}/authorize-payment",
            new AuthorizePaymentMethodRequest("fake-token"));

        await ShouldBeProblemAsync(again, HttpStatusCode.Conflict, "JobContract.NotAwaitingPayment");
        (await PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Released);
    }

    // ---- E. Payout response lost: paid twice?

    [Fact]
    public async Task E_Payout_with_a_lost_response_is_retried_with_the_same_key_and_pays_once()
    {
        var hire = await StartedHireAsync();
        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        UseGateway(payout: FakePaymentOutcome.SucceedButResponseLost);
        (await ApproveAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // release, then the payout: paid, but the answer is lost

        var escrow = await PaymentAsync(hire);
        var waiting = await PayoutAsync(hire);
        waiting.Status.ShouldBe(PayoutStatus.Paying);
        waiting.RetryCount.ShouldBe(1);
        factory.Jobs.Scheduled.ShouldContain(j => j.Command.Equals(new PayoutContractor(escrow.Id, 1)));

        UseGateway();
        factory.Clock.Advance(PastRetryDelay);
        await factory.RunDueJobsAsync();
        await factory.DrainOutboxAsync();

        var payout = await PayoutAsync(hire);
        payout.Status.ShouldBe(PayoutStatus.PaidOut);
        PayoutCalls(escrow.Id).Select(c => c.IdempotencyKey).ShouldBe([$"{escrow.Id}:payout-1", $"{escrow.Id}:payout-1"]);
        PayoutsApplied(escrow.Id).ShouldHaveSingleItem().Amount.ShouldBe(90m); // one payment only
        (await CountEventsAsync(nameof(ContractorPaidOut), hire.ContractId)).ShouldBe(1);

        // Running it again (a repeated EscrowReleased) calls nothing and creates no second payout.
        (await SendAsync(new PayoutContractor(escrow.Id, 1))).IsError.ShouldBeFalse();
        PayoutCalls(escrow.Id).Count.ShouldBe(2);
        (await factory.WithDbAsync(db => db.Payouts.CountAsync(p => p.EscrowPaymentId == escrow.Id))).ShouldBe(1);
    }

    // ---- F. Payout declined, and the retry limit

    [Fact]
    public async Task F_Declined_payout_is_retried_with_a_new_key_and_then_succeeds()
    {
        var hire = await StartedHireAsync();
        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        factory.TestGateway.NextPayoutResults.Enqueue(PaymentGatewayResult.Declined("test_payout_declined"));
        (await ApproveAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // attempt 1 declined -> ContractorPayoutFailed -> P20 -> attempt 2 paid

        var escrow = await PaymentAsync(hire);
        var payout = await PayoutAsync(hire);
        payout.Status.ShouldBe(PayoutStatus.PaidOut);
        payout.Attempt.ShouldBe(2);
        payout.RetryCount.ShouldBe(1);
        factory.TestGateway.OverriddenPayoutKeys.ShouldContain($"{escrow.Id}:payout-1");
        PayoutsApplied(escrow.Id).ShouldHaveSingleItem().IdempotencyKey.ShouldBe($"{escrow.Id}:payout-2");
        (await CountEventsAsync(nameof(ContractorPayoutFailed), hire.ContractId)).ShouldBe(1);
        AdminAlertsAbout(hire.ContractId).ShouldBeEmpty();
    }

    [Fact]
    public async Task F_Payout_declined_every_time_stops_after_PayoutMaxRetries_and_alerts_Admins()
    {
        var hire = await StartedHireAsync();
        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        UseGateway(payout: FakePaymentOutcome.Decline);
        (await ApproveAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        var escrow = await PaymentAsync(hire);
        var payout = await PayoutAsync(hire);
        payout.Status.ShouldBe(PayoutStatus.Failed);
        payout.NeedsAdmin.ShouldBeTrue();
        PayoutCalls(escrow.Id).Select(c => c.IdempotencyKey).ShouldBe(
            Enumerable.Range(1, 4).Select(n => $"{escrow.Id}:payout-{n}")); // 1 + PayoutMaxRetries (3)
        PayoutsApplied(escrow.Id).ShouldBeEmpty();
        (await CountEventsAsync(nameof(ContractorPayoutFailed), hire.ContractId)).ShouldBe(4);
        var alert = AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody;
        alert.ShouldContain(nameof(PaymentProblemKind.PayoutFailed));
        alert.ShouldContain("refused on every attempt");

        // Nothing restarts it by itself.
        (await SendAsync(new PayoutContractor(escrow.Id, 5))).IsError.ShouldBeFalse();
        PayoutCalls(escrow.Id).Count.ShouldBe(4);
    }

    [Fact]
    public async Task F_Payout_that_never_answers_keeps_its_key_and_then_alerts_Admins()
    {
        var hire = await StartedHireAsync();
        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        UseGateway(payout: FakePaymentOutcome.Unavailable);
        (await ApproveAsync(hire)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();
        var escrow = await PaymentAsync(hire);

        for (var i = 0; i < 3; i++)
        {
            factory.Clock.Advance(PastRetryDelay);
            await factory.RunDueJobsAsync();
        }

        await factory.DrainOutboxAsync();

        var payout = await PayoutAsync(hire);
        payout.Status.ShouldBe(PayoutStatus.Failed);
        payout.NeedsAdmin.ShouldBeTrue();
        payout.Attempt.ShouldBe(1);
        payout.LastFailureCode.ShouldBe(Payout.OutcomeUnknownCode);
        PayoutCalls(escrow.Id).Select(c => c.IdempotencyKey).ShouldBe(Enumerable.Repeat($"{escrow.Id}:payout-1", 4));
        factory.Jobs.Scheduled.ShouldNotContain(j => j.Command.Equals(new PayoutContractor(escrow.Id, 1)));
        AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain("never got an answer");
    }

    // ---- G. Fee rounding

    [Fact]
    public async Task G_Fee_is_rounded_to_cents_and_fee_plus_net_equal_the_released_amount()
    {
        var hire = await ApprovedHireAsync(price: 33.33m);

        var escrow = await PaymentAsync(hire);
        var payout = await PayoutAsync(hire);
        payout.GrossAmount.ShouldBe(33.33m);
        payout.PlatformFeePercent.ShouldBe(10m);
        payout.PlatformFee.ShouldBe(3.33m);
        payout.NetAmount.ShouldBe(30.00m);
        (payout.PlatformFee + payout.NetAmount).ShouldBe(escrow.Amount);
        PayoutsApplied(escrow.Id).ShouldHaveSingleItem().Amount.ShouldBe(30.00m);
        var fee = await factory.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.EventName == nameof(PlatformFeeDeducted) && m.Content.Contains(hire.ContractId.ToString()))
            .Select(m => m.Content).SingleAsync());
        fee.ShouldContain("3.33");
    }

    // ---- H. Reviewing twice, or too early

    [Fact]
    public async Task H_Reviews_need_approved_and_released_work()
    {
        var hire = await StartedHireAsync();
        await ShouldBeProblemAsync(await ReviewContractorAsync(hire), HttpStatusCode.Conflict, "Review.WorkNotApproved");
        await ShouldBeProblemAsync(await ReviewCustomerAsync(hire), HttpStatusCode.Conflict, "Review.WorkNotApproved");

        (await CompleteAsync(hire)).EnsureSuccessStatusCode();
        (await ApproveAsync(hire)).EnsureSuccessStatusCode();

        // Approved, but P19 has not released the escrow yet (outbox not run).
        await ShouldBeProblemAsync(await ReviewContractorAsync(hire), HttpStatusCode.Conflict, "Review.EscrowNotReleased");

        await factory.DrainOutboxAsync();
        (await ReviewContractorAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task H_Each_side_reviews_once_and_only_its_own_side()
    {
        var hire = await ApprovedHireAsync();
        var other = await ApprovedHireAsync();

        await ShouldBeProblemAsync(await ReviewContractorAsync(hire, client: other.Customer), HttpStatusCode.Forbidden,
            "JobContract.NotCustomer");
        await ShouldBeProblemAsync(await ReviewCustomerAsync(hire, client: other.Contractor), HttpStatusCode.Forbidden,
            "JobContract.NotContractor");
        (await ReviewCustomerAsync(hire, client: hire.Customer)).StatusCode.ShouldBe(HttpStatusCode.Forbidden); // no Contractor role
        (await ReviewContractorAsync(hire, rating: 6)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReviewContractorAsync(hire, rating: 0)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await ReviewContractorAsync(hire, rating: 3)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ShouldBeProblemAsync(await ReviewContractorAsync(hire), HttpStatusCode.Conflict, "Review.AlreadyReviewed");
        (await ReviewCustomerAsync(hire)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ShouldBeProblemAsync(await ReviewCustomerAsync(hire), HttpStatusCode.Conflict, "Review.AlreadyReviewed");

        (await factory.WithDbAsync(db => db.Reviews.CountAsync(r => r.JobContractId == hire.ContractId))).ShouldBe(2);
        var profile = (await hire.Customer.GetFromJsonAsync<Application.Marketplace.Queries.ContractorPublicProfileDto>(
            $"/api/contractors/{hire.ProfileId}"))!;
        profile.Rating.ShouldBe(3m);
        profile.ReviewCount.ShouldBe(1);
    }

    [Fact]
    public async Task H_Two_reviews_of_the_same_side_at_the_same_moment_save_only_one()
    {
        var hire = await ApprovedHireAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ReviewContractorAsync(hire)));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(3);
        (await factory.WithDbAsync(db => db.Reviews.CountAsync(r => r.JobContractId == hire.ContractId))).ShouldBe(1);
    }

    // ---- J. Daily reconciliation knows the new states (D-105)

    [Fact]
    public async Task J_Reconciliation_checks_work_release_and_payout_states()
    {
        var clean = await ApprovedHireAsync();
        var autoClean = await StartedHireAsync();

        var startedWithoutEscrow = await StartedHireAsync();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE EscrowPayments SET Status = 'Authorized' WHERE JobContractId = {startedWithoutEscrow.ContractId}"));

        var releasedWithoutPayout = await ApprovedHireAsync();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM Payouts WHERE JobContractId = {releasedWithoutPayout.ContractId}"));

        var stuckPayout = await StartedHireAsync();
        (await CompleteAsync(stuckPayout)).EnsureSuccessStatusCode();
        UseGateway(payout: FakePaymentOutcome.Unavailable);
        (await ApproveAsync(stuckPayout)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // Paying; its retry job is never run, as if it was lost
        UseGateway();
        var stuckEscrowId = (await PaymentAsync(stuckPayout)).Id;
        RemoveScheduled(new PayoutContractor(stuckEscrowId, 1));

        var approvedNotReleased = await StartedHireAsync();
        (await CompleteAsync(approvedNotReleased)).EnsureSuccessStatusCode();
        (await ApproveAsync(approvedNotReleased)).EnsureSuccessStatusCode(); // P19 not run yet

        var tooEarly = await ReconcileAsync();
        tooEarly.IsError.ShouldBeFalse();
        AdminAlertsAbout(startedWithoutEscrow.ContractId).ShouldHaveSingleItem(); // a working contract needs a Funded escrow at once
        AdminAlertsAbout(approvedNotReleased.ContractId).ShouldBeEmpty(); // within the grace period
        AdminAlertsAbout(releasedWithoutPayout.ContractId).ShouldBeEmpty();
        AdminAlertsAbout(stuckPayout.ContractId).ShouldBeEmpty();

        var grace = factory.Services.GetRequiredService<IOptions<PaymentReconciliationOptions>>().Value.GracePeriod;
        factory.Clock.Advance(grace + TimeSpan.FromMinutes(1));
        (await ReconcileAsync()).Value.ShouldBeGreaterThanOrEqualTo(4);

        var alert = factory.Emails.SentTo(TaskMarketApiFactory.AdminEmail).Last(m => m.Subject == AdminAlertSubject).TextBody;
        alert.ShouldContain($"contract {startedWithoutEscrow.ContractId}");
        alert.ShouldContain($"contract {approvedNotReleased.ContractId}");
        alert.ShouldContain($"contract {releasedWithoutPayout.ContractId}");
        alert.ShouldContain("no payout was started");
        alert.ShouldContain($"contract {stuckPayout.ContractId}");
        alert.ShouldContain("payout has been Paying");
        alert.ShouldNotContain(clean.ContractId.ToString());
        alert.ShouldNotContain(autoClean.ContractId.ToString());

        await factory.DrainOutboxAsync(); // let the approved one finish so later tests see a clean state
    }

    // ---- Helpers (money)

    private Task<ErrorOr<int>> ReconcileAsync() =>
        factory.WithScopeAsync(async sp => await sp.GetRequiredService<ISender>().Send(new ReconcileEscrowFunding()));

    private void RemoveScheduled(object command)
    {
        var keep = new List<(object Command, DateTime RunAtUtc)>();
        while (factory.Jobs.Scheduled.TryDequeue(out var job))
        {
            if (!job.Command.Equals(command))
            {
                keep.Add(job);
            }
        }

        foreach (var job in keep)
        {
            factory.Jobs.Scheduled.Enqueue(job);
        }
    }
}

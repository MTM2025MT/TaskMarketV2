using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Execution.Queries;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Finance.Queries;
using TaskMarket.Application.Marketplace.Queries;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Marketplace;
using TaskMarket.Infrastructure.Payments;
using static TaskMarket.Api.IntegrationTests.Infrastructure.ContractScenarios;

namespace TaskMarket.Api.IntegrationTests.Execution;

/// <summary>
/// Phase 4b end to end: rows 2.4 to 2.8 and 2.10 to 2.12, policies P12 to P15 (refund half of P14), P22, the StartWork
/// reminder (D-114), and the "things to look at" D to H of docs/PHASE-4-REVIEW.md.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CancellationFlowTests(TaskMarketApiFactory factory) : IDisposable
{
    private static readonly TimeSpan Grace = TimeSpan.FromHours(2);
    private readonly ContractScenarios s = new(factory);

    public void Dispose()
    {
        factory.Clock.Reset();
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions();
    }

    // ---- Phase 4b end to end

    [Fact]
    public async Task Done_4b_late_cancel_pays_the_fee_to_the_contractor_and_a_no_show_refunds_credits_closes_and_reposts()
    {
        // Late cancellation by the customer: 10 % fee to the contractor (minus the platform fee), the rest back.
        var cancelled = await s.FundedHireAsync(scheduledIn: TimeSpan.FromDays(2));
        factory.Clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromHours(12)); // 12 hours before the job
        (await s.PostAsync(cancelled.Customer, cancelled, "cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await s.SettleAsync(); // P13 refund minus fee, P20 payout of the fee, P22 close

        var escrow = await s.PaymentAsync(cancelled);
        escrow.Status.ShouldBe(EscrowPaymentStatus.PartiallyRefunded);
        s.MoneyMoved(escrow).ShouldBe([
            (FakePaymentGateway.AuthorizeOperation, Price),
            (FakePaymentGateway.CaptureOperation, Price),
            (FakePaymentGateway.RefundOperation, 90m),
            (FakePaymentGateway.PayoutOperation, 9m), // fee 10.00 minus 10 % platform fee
        ]);
        var payout = (await s.PayoutAsync(cancelled))!;
        (payout.GrossAmount, payout.PlatformFee, payout.NetAmount).ShouldBe((10m, 1m, 9m));
        (await s.ContractAsync(cancelled)).Status.ShouldBe(JobContractStatus.CancelledByCustomer);
        (await s.TaskAsync(cancelled)).Status.ShouldBe(TaskItemStatus.Closed);
        (await s.SubjectsToAsync(cancelled.CustomerId)).ShouldContain("TaskMarket: Your payment was partly refunded");
        (await s.SubjectsToAsync(cancelled.ContractorId)).ShouldContain("TaskMarket: A job was cancelled");
        (await s.SubjectsToAsync(cancelled.ContractorId)).ShouldContain("TaskMarket: You have been paid");
        var seenByContractor = (await cancelled.Contractor.GetFromJsonAsync<JobContractDto>($"/api/job-contracts/{cancelled.ContractId}"))!;
        seenByContractor.Escrow!.Status.ShouldBe(nameof(EscrowPaymentStatus.PartiallyRefunded));
        seenByContractor.Escrow.ContractorShareAmount.ShouldBe(10m);
        seenByContractor.Escrow.RefundAmount.ShouldBeNull(); // the customer's refund is not the contractor's business
        seenByContractor.CancelledAtUtc.ShouldNotBeNull();

        // No-show: reminder at the date, no-show after the grace period, full refund, credit, task closed, repost.
        factory.Clock.Reset();
        var noShow = await s.FundedHireAsync(scheduledIn: TimeSpan.FromDays(1));
        var contract = await s.ContractAsync(noShow);
        contract.NoShowAtUtc.ShouldBe(contract.ScheduledDateUtc + Grace);

        factory.Clock.Advance(contract.ScheduledDateUtc - factory.Clock.UtcNow + TimeSpan.FromSeconds(1));
        await s.SettleAsync();
        (await s.SubjectsToAsync(noShow.ContractorId)).ShouldContain("TaskMarket: Please start the work");
        (await s.ContractAsync(noShow)).Status.ShouldBe(JobContractStatus.Funded);

        factory.Clock.Advance(Grace);
        await s.SettleAsync(); // P12 no-show -> P14 refund, P15 credit, P22 close

        (await s.ContractAsync(noShow)).Status.ShouldBe(JobContractStatus.ContractorNoShow);
        var refunded = await s.PaymentAsync(noShow);
        refunded.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        s.MoneyMoved(refunded).Last().ShouldBe((FakePaymentGateway.RefundOperation, Price));
        var wallet = (await noShow.Customer.GetFromJsonAsync<WalletDto>("/api/wallet/me"))!;
        wallet.Balance.ShouldBe(s.Marketplace.NoShowDiscountCreditAmount);
        wallet.Credits.ShouldHaveSingleItem().JobContractId.ShouldBe(noShow.ContractId);
        (await s.TaskAsync(noShow)).Status.ShouldBe(TaskItemStatus.Closed);
        var customerMail = await s.SubjectsToAsync(noShow.CustomerId);
        customerMail.ShouldContain("TaskMarket: Your contractor did not show up");
        customerMail.ShouldContain("TaskMarket: Your payment was refunded");
        customerMail.ShouldContain("TaskMarket: You received a discount credit");
        (await s.SubjectsToAsync(noShow.ContractorId)).ShouldContain("TaskMarket: You were marked as a no-show");

        // The old contractor lost the private details; the customer reposts the task as a draft and publishes it again.
        var forOldContractor = (await noShow.Contractor.GetFromJsonAsync<TaskDto>($"/api/tasks/{noShow.TaskId}"))!;
        forOldContractor.Private.ShouldBeNull();
        await s.RepostAndPublishAgainAsync(noShow);
    }

    // ---- 2.5 WithdrawFromTask (P14 refund, P22 close)

    [Fact]
    public async Task Contractor_withdrawal_refunds_in_full_and_closes_the_task()
    {
        var hire = await s.FundedHireAsync();

        (await s.PostAsync(hire.Contractor, hire, "withdraw")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await s.SettleAsync();

        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.CancelledByContractor);
        var payment = await s.PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        s.MoneyMoved(payment).Last().ShouldBe((FakePaymentGateway.RefundOperation, Price));
        (await s.PayoutAsync(hire)).ShouldBeNull();
        (await s.TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Closed);
        (await s.SubjectsToAsync(hire.CustomerId)).ShouldContain("TaskMarket: Your contractor withdrew");
        (await factory.WithDbAsync(db => db.CustomerWallets.AnyAsync(w => w.CustomerAccountId == hire.CustomerId))).ShouldBeFalse();
    }

    [Fact]
    public async Task Cancel_and_withdraw_are_only_for_the_right_party_and_state()
    {
        var hire = await s.HireAsync();
        await ShouldBeRefusedAsync(await s.PostAsync(hire.Customer, hire, "cancel"), "JobContract.CannotCancel"); // not paid yet
        await ShouldBeRefusedAsync(await s.PostAsync(hire.Contractor, hire, "withdraw"), "JobContract.CannotCancel");
        await s.FundAsync(hire);

        var (stranger, _) = await factory.CreateCustomerAsync("stranger");
        await ShouldBeProblemAsync(await s.PostAsync(stranger, hire, "cancel"), HttpStatusCode.Forbidden, "JobContract.NotCustomer");
        (await s.PostAsync(hire.Customer, hire, "withdraw")).StatusCode.ShouldBe(HttpStatusCode.Forbidden); // no Contractor role
        await ShouldBeProblemAsync(await hire.Customer.PostAsync($"/api/job-contracts/{Guid.NewGuid()}/cancel", null),
            HttpStatusCode.NotFound, "JobContract.NotFound");

        // Repost only a closed task, and only its customer.
        await ShouldBeRefusedAsync(await hire.Customer.PostAsync($"/api/tasks/{hire.TaskId}/repost", null), "Task.NotClosed");
        (await s.PostAsync(hire.Customer, hire, "cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await s.SettleAsync();
        await ShouldBeProblemAsync(await stranger.PostAsync($"/api/tasks/{hire.TaskId}/repost", null), HttpStatusCode.Forbidden, "Task.NotOwner");
        await ShouldBeRefusedAsync(await s.PostAsync(hire.Customer, hire, "cancel"), "JobContract.CannotCancel"); // twice
    }

    // ---- D. Cancel vs StartWork

    [Fact]
    public async Task D_Cancel_after_StartWork_is_refused()
    {
        var hire = await s.FundedHireAsync();
        (await s.PostAsync(hire.Contractor, hire, "start-work")).EnsureSuccessStatusCode();

        await ShouldBeRefusedAsync(await s.PostAsync(hire.Customer, hire, "cancel"), "JobContract.WorkAlreadyStarted");
        await ShouldBeRefusedAsync(await s.PostAsync(hire.Contractor, hire, "withdraw"), "JobContract.WorkAlreadyStarted");
        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.WorkStarted);
    }

    [Fact]
    public async Task D_Cancel_and_StartWork_at_the_same_moment_only_one_wins()
    {
        for (var run = 0; run < 3; run++)
        {
            var hire = await s.FundedHireAsync();

            var responses = await Task.WhenAll(
                s.PostAsync(hire.Customer, hire, "cancel"), s.PostAsync(hire.Contractor, hire, "start-work"));
            await s.SettleAsync();

            responses.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
            responses.Single(r => !r.IsSuccessStatusCode).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var contract = await s.ContractAsync(hire);
            var payment = await s.PaymentAsync(hire);
            if (responses[0].IsSuccessStatusCode)
            {
                contract.Status.ShouldBe(JobContractStatus.CancelledByCustomer);
                payment.Status.ShouldBe(EscrowPaymentStatus.Refunded); // 7 days ahead: free
            }
            else
            {
                contract.Status.ShouldBe(JobContractStatus.WorkStarted);
                payment.Status.ShouldBe(EscrowPaymentStatus.Funded); // no money moved
            }
        }
    }

    // ---- E. The fee is decided by the cancel time

    [Fact]
    public async Task E_The_fee_is_decided_by_the_cancel_time_even_when_the_refund_runs_late()
    {
        // Cancelled two days early (free), but the refund only runs one hour before the job.
        var early = await s.FundedHireAsync(scheduledIn: TimeSpan.FromDays(3));
        (await s.PostAsync(early.Customer, early, "cancel")).EnsureSuccessStatusCode();
        factory.Clock.Advance(TimeSpan.FromDays(3) - TimeSpan.FromHours(1));
        await s.SettleAsync();

        var free = await s.PaymentAsync(early);
        free.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        s.MoneyMoved(free).Last().ShouldBe((FakePaymentGateway.RefundOperation, Price));
        (await s.PayoutAsync(early)).ShouldBeNull();
        (await s.CountEventsAsync(nameof(CancellationFeeCharged), free.Id)).ShouldBe(0);

        // Cancelled late: the fee and the refund add up to the escrow.
        factory.Clock.Reset();
        var late = await s.FundedHireAsync(price: 33.33m, scheduledIn: TimeSpan.FromHours(30));
        factory.Clock.Advance(TimeSpan.FromHours(8)); // 22 hours before the job
        (await s.PostAsync(late.Customer, late, "cancel")).EnsureSuccessStatusCode();
        await s.SettleAsync();

        var charged = await s.PaymentAsync(late);
        charged.Status.ShouldBe(EscrowPaymentStatus.PartiallyRefunded);
        (charged.RefundAmount, charged.ContractorShareAmount).ShouldBe((30.00m, 3.33m));
        (charged.RefundAmount + charged.ContractorShareAmount).ShouldBe(charged.Amount);
        (await s.PayoutAsync(late))!.GrossAmount.ShouldBe(3.33m);
    }

    // ---- F. No-show timer and the StartWork reminder

    [Fact]
    public async Task F_No_show_timer_waits_for_the_grace_period_and_does_nothing_after_StartWork()
    {
        var hire = await s.FundedHireAsync(scheduledIn: TimeSpan.FromDays(1));
        var contract = await s.ContractAsync(hire);
        factory.Jobs.Scheduled.ShouldContain(j => j.Command.Equals(new MarkContractorNoShow(hire.ContractId))
                                                   && j.RunAtUtc == contract.NoShowAtUtc);
        factory.Jobs.Scheduled.ShouldContain(j => j.Command.Equals(new RemindContractorToStartWork(hire.ContractId))
                                                   && j.RunAtUtc == contract.ScheduledDateUtc);

        // A timer that fires a second early does nothing.
        factory.Clock.Advance(contract.NoShowAtUtc!.Value - factory.Clock.UtcNow - TimeSpan.FromSeconds(1));
        await s.SendOkAsync(new MarkContractorNoShow(hire.ContractId));
        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded);

        // The contractor is there after all: StartWork, then the no-show timer does nothing.
        (await s.PostAsync(hire.Contractor, hire, "start-work")).EnsureSuccessStatusCode();
        factory.Clock.Advance(TimeSpan.FromMinutes(5));
        await s.SettleAsync();
        await s.SendOkAsync(new MarkContractorNoShow(hire.ContractId));

        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.WorkStarted);
        (await s.CountEventsAsync(nameof(ContractorNoShow), hire.ContractId)).ShouldBe(0);
        (await s.PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Funded);
    }

    [Fact]
    public async Task F_A_contract_funded_after_its_date_still_gets_the_full_grace_period_and_one_reminder()
    {
        var hire = await s.HireAsync(scheduledIn: TimeSpan.FromHours(2));
        factory.Clock.Advance(TimeSpan.FromHours(3)); // the customer pays after the scheduled date (window still open)
        await s.FundAsync(hire);

        var contract = await s.ContractAsync(hire);
        contract.NoShowAtUtc!.Value.ShouldBeGreaterThan(contract.FundedAtUtc!.Value + Grace - TimeSpan.FromSeconds(1));
        await s.SettleAsync(); // the reminder is due at once
        await s.SendOkAsync(new RemindContractorToStartWork(hire.ContractId)); // a repeated timer sends nothing
        await s.SettleAsync();

        factory.Emails.SentTo(await s.EmailOfAsync(hire.ContractorId)).Count(m => m.Subject == "TaskMarket: Please start the work")
            .ShouldBe(1);
        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Funded); // not a no-show yet
        factory.Clock.Advance(Grace);
        await s.SettleAsync();
        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.ContractorNoShow);
    }

    // ---- G. Outbox duplicates

    [Fact]
    public async Task G_Refund_credit_and_close_happen_once_when_the_commands_run_twice()
    {
        var hire = await s.FundedHireAsync(scheduledIn: TimeSpan.FromDays(1));
        factory.Clock.Advance(TimeSpan.FromDays(1) + Grace + TimeSpan.FromSeconds(1));
        await s.SettleAsync();
        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.ContractorNoShow);

        await s.SendOkAsync(new MarkContractorNoShow(hire.ContractId));
        await s.SendOkAsync(FullRefundFor(hire));
        await s.SendOkAsync(new IssueDiscountCredit(hire.CustomerId, hire.ContractId));
        await s.SendOkAsync(CloseTaskFor(hire));
        await s.SettleAsync();

        var payment = await s.PaymentAsync(hire);
        s.MoneyMoved(payment).Count(m => m.Operation == FakePaymentGateway.RefundOperation).ShouldBe(1);
        (await s.CountEventsAsync(nameof(ContractorNoShow), hire.ContractId)).ShouldBe(1);
        (await s.CountEventsAsync(nameof(DiscountCreditIssued), hire.ContractId)).ShouldBe(1);
        (await s.CountEventsAsync(nameof(TaskClosed), hire.TaskId)).ShouldBe(1);
        (await hire.Customer.GetFromJsonAsync<WalletDto>("/api/wallet/me"))!.Balance.ShouldBe(s.Marketplace.NoShowDiscountCreditAmount);
    }

    [Fact]
    public async Task G_A_refund_is_never_started_for_a_contract_whose_cause_does_not_hold()
    {
        var hire = await s.FundedHireAsync();

        await s.SendOkAsync(FullRefundFor(hire)); // the contract is still Funded: no cause
        await s.SendOkAsync(new RefundEscrowMinusCancellationFee(hire.ContractId));
        await s.SendOkAsync(new IssueDiscountCredit(hire.CustomerId, hire.ContractId));
        await s.SendOkAsync(CloseTaskFor(hire));

        (await s.PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Funded);
        (await s.TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Assigned);
        (await factory.WithDbAsync(db => db.CustomerWallets.AnyAsync(w => w.CustomerAccountId == hire.CustomerId))).ShouldBeFalse();
    }

    // ---- H. A failed refund needs an Admin; the fee is paid only after the refund

    [Fact]
    public async Task H_A_declined_partial_refund_waits_for_an_Admin_and_the_fee_is_paid_only_after_it()
    {
        var hire = await s.FundedHireAsync(scheduledIn: TimeSpan.FromHours(30));
        factory.Clock.Advance(TimeSpan.FromHours(8));
        s.UseGateway(refund: FakePaymentOutcome.Decline);
        (await s.PostAsync(hire.Customer, hire, "cancel")).EnsureSuccessStatusCode();
        await s.SettleAsync();

        var failed = await s.PaymentAsync(hire);
        failed.Status.ShouldBe(EscrowPaymentStatus.RefundFailed);
        failed.NeedsAdmin.ShouldBeTrue();
        (await s.PayoutAsync(hire)).ShouldBeNull(); // no fee for the contractor before the customer got the rest
        s.AdminAlertsAbout(hire.ContractId).ShouldHaveSingleItem().TextBody.ShouldContain(nameof(PaymentProblemKind.RefundFailed));

        var admin = await s.AdminAsync();
        var issues = (await admin.GetFromJsonAsync<PagedResult<PaymentIssueDto>>("/api/admin/payment-issues?pageSize=100"))!;
        issues.Items.Where(i => i.Id == failed.Id).ShouldHaveSingleItem().Amount.ShouldBe(Price);
        (await admin.PostAsJsonAsync($"/api/admin/escrow-payments/{failed.Id}/record-result",
            new { result = "Succeeded", providerReference = "provider-refund-1", note = "Refunded by hand." })).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
        s.UseGateway();
        await s.SettleAsync();

        (await s.PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.PartiallyRefunded);
        (await s.PayoutAsync(hire))!.Status.ShouldBe(PayoutStatus.PaidOut);
    }

    // ---- Reconciliation knows the 4b states (D-127)

    [Fact]
    public async Task R_Reconciliation_reports_an_ended_contract_whose_refund_did_not_start_and_parts_that_do_not_add_up()
    {
        var notStarted = await s.FundedHireAsync();
        (await s.PostAsync(notStarted.Customer, notStarted, "cancel")).EnsureSuccessStatusCode(); // the outbox has not run yet

        var mismatched = await s.FundedHireAsync(scheduledIn: TimeSpan.FromHours(30));
        factory.Clock.Advance(TimeSpan.FromHours(8));
        (await s.PostAsync(mismatched.Customer, mismatched, "cancel")).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync(); // drains both contracts' events …
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE EscrowPayments SET Status = 'Funded', RefundAmount = NULL, ContractorShareAmount = NULL WHERE JobContractId = {notStarted.ContractId}"));
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE EscrowPayments SET ContractorShareAmount = 5 WHERE JobContractId = {mismatched.ContractId}"));
        factory.Clock.Advance(TimeSpan.FromHours(2)); // past the reconciliation grace period

        (await s.ReconcileAsync()).Value.ShouldBeGreaterThanOrEqualTo(2);

        var alert = factory.Emails.SentTo(TaskMarketApiFactory.AdminEmail).Last(m => m.Subject == AdminAlertSubject).TextBody;
        alert.ShouldContain($"contract {notStarted.ContractId}");
        alert.ShouldContain("the refund did not start");
        alert.ShouldContain($"contract {mismatched.ContractId}");
        alert.ShouldContain("the parts do not add up");
    }
}

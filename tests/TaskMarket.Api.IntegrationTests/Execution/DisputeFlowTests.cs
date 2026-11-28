using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Communication.Queries;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Execution.Queries;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Identity.Commands;
using TaskMarket.Application.Identity.Queries;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Identity;
using TaskMarket.Domain.Marketplace;
using TaskMarket.Infrastructure.Payments;
using static TaskMarket.Api.IntegrationTests.Infrastructure.ContractScenarios;

namespace TaskMarket.Api.IntegrationTests.Execution;

/// <summary>
/// Phase 4c end to end: rows 2.9 and 2.18 to 2.23, policies P14 (penalty), P17, P18, P19, P21, P22, fines (D-124), suspension
/// (D-125), and the "things to look at" I to R of docs/PHASE-4-REVIEW.md.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DisputeFlowTests(TaskMarketApiFactory factory) : IDisposable
{
    private static readonly TimeSpan Window = TimeSpan.FromHours(48);
    private readonly ContractScenarios s = new(factory);

    public void Dispose()
    {
        factory.Clock.Reset();
        factory.PaymentOptions.CurrentValue = new FakePaymentGatewayOptions();
    }

    // ---- Phase 4c end to end

    [Fact]
    public async Task Done_4c_reject_dispute_split_refunds_the_customer_part_and_pays_the_contractor_minus_fee_and_fine()
    {
        // The contractor already has one penalty; withdrawing from a first job makes it his second: a fine of 50.
        var first = await s.FundedHireAsync();
        await s.SetPenaltyCountAsync(first, 1);
        (await s.PostAsync(first.Contractor, first, "withdraw")).EnsureSuccessStatusCode();
        await s.SettleAsync();
        (await s.FinesAsync(first)).ShouldHaveSingleItem().OpenAmount.ShouldBe(s.Marketplace.ContractorFineAmount);

        // Second job: done, rejected, disputed by the contractor; the customer adds evidence; both chat.
        var hire = await s.CompletedHireAsync(sameContractorAs: first);
        (await s.PostAsync(hire.Customer, hire, "reject-work")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var disputeId = await s.RaiseDisputeAsync(hire.Contractor, hire);
        (await hire.Customer.PostAsJsonAsync($"/api/disputes/{disputeId}/evidence",
            new DisputeEvidenceRequest("The tap still leaks.", ["https://photos.example/leak.jpg"]))).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
        await s.SettleAsync(); // P18 freezes the escrow
        (await s.PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Frozen);
        var dispute = (await hire.Contractor.GetFromJsonAsync<DisputeDto>($"/api/disputes/{disputeId}"))!;
        (await hire.Customer.PostAsJsonAsync($"/api/chats/{dispute.ChatChannelId}/messages", new SendMessageRequest("It leaks.")))
            .EnsureSuccessStatusCode();

        // The Admin reads the open disputes, the evidence and the chat, then splits 70 % for the contractor.
        var admin = await s.AdminAsync();
        var open = (await admin.GetFromJsonAsync<PagedResult<DisputeDto>>("/api/admin/disputes?pageSize=100"))!;
        var listed = open.Items.Where(d => d.Id == disputeId).ShouldHaveSingleItem();
        listed.Evidence.Select(e => e.Side).ShouldBe([nameof(DisputeSide.Contractor), nameof(DisputeSide.Customer)]);
        listed.EscrowStatus.ShouldBe(nameof(EscrowPaymentStatus.Frozen));
        (await admin.GetFromJsonAsync<PagedResult<ChatMessageDto>>($"/api/admin/disputes/{disputeId}/chat"))!.Items
            .ShouldHaveSingleItem().Text.ShouldBe("It leaks.");
        (await s.ResolveAsync(admin, disputeId, "WithSplit", 70)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await s.SettleAsync(); // P21 split, P20 payout, P22 close

        var escrow = await s.PaymentAsync(hire);
        escrow.Status.ShouldBe(EscrowPaymentStatus.Split);
        s.MoneyMoved(escrow).ShouldBe([
            (FakePaymentGateway.AuthorizeOperation, Price),
            (FakePaymentGateway.CaptureOperation, Price),
            (FakePaymentGateway.RefundOperation, 30m),
            (FakePaymentGateway.PayoutOperation, 13m), // 70 − 7 platform fee − 50 open fine
        ]);
        var payout = (await s.PayoutAsync(hire))!;
        (payout.GrossAmount, payout.PlatformFee, payout.FineDeducted, payout.NetAmount).ShouldBe((70m, 7m, 50m, 13m));
        (await s.FinesAsync(first)).Single().Status.ShouldBe(ContractorFineStatus.Paid);
        var profile = (await hire.Contractor.GetFromJsonAsync<ContractorProfileDto>("/api/contractor-profiles/me"))!;
        (profile.PenaltyCount, profile.OpenFineAmount, profile.IsSuspended).ShouldBe((2, 0m, false)); // a split is no penalty
        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.DisputeResolved);
        (await s.TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Closed);
        (await hire.Customer.GetFromJsonAsync<DisputeDto>($"/api/disputes/{disputeId}"))!.Status
            .ShouldBe(nameof(DisputeStatus.ResolvedWithSplit));

        (await s.SubjectsToAsync(hire.ContractorId)).ShouldContain("TaskMarket: Your work was rejected");
        (await s.SubjectsToAsync(hire.CustomerId)).ShouldContain("TaskMarket: A dispute was raised");
        factory.Emails.SentTo(TaskMarketApiFactory.AdminEmail).ShouldContain(m => m.Subject == "TaskMarket: A dispute needs a decision"
            && m.TextBody.Contains(disputeId.ToString(), StringComparison.Ordinal));
        (await s.SubjectsToAsync(hire.CustomerId)).ShouldContain("TaskMarket: The dispute was decided");
        factory.Emails.SentTo(await s.EmailOfAsync(hire.ContractorId)).ShouldContain(m => m.Subject == "TaskMarket: You have been paid"
            && m.TextBody.Contains("open fines taken 50.00", StringComparison.Ordinal));
        (await s.SubjectsToAsync(hire.ContractorId)).ShouldContain("TaskMarket: You received a fine");
    }

    // ---- 2.18 + D-119: no dispute in time, the rejection stands

    [Fact]
    public async Task A_rejection_without_a_dispute_refunds_in_full_without_penalty_and_closes_the_task()
    {
        var hire = await s.CompletedHireAsync();
        (await s.PostAsync(hire.Customer, hire, "reject-work")).EnsureSuccessStatusCode();
        await s.SettleAsync();
        (await s.PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Funded); // not before the window ends

        factory.Clock.Advance(Window + TimeSpan.FromSeconds(1));
        await s.SettleAsync(); // P17 refund and P22 close at the window end

        var payment = await s.PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        s.MoneyMoved(payment).Last().ShouldBe((FakePaymentGateway.RefundOperation, Price));
        (await s.TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Closed);
        (await s.ProfileAsync(hire)).PenaltyCount.ShouldBe(0);
        await ShouldBeRefusedAsync(await s.DisputeAsync(hire.Contractor, hire), "JobContract.DisputeWindowClosed");
    }

    // ---- I. Reject vs auto-approve

    [Fact]
    public async Task I_The_auto_approve_timer_after_a_rejection_does_nothing_and_reject_after_approval_is_refused()
    {
        var rejected = await s.CompletedHireAsync();
        (await s.PostAsync(rejected.Customer, rejected, "reject-work")).EnsureSuccessStatusCode();
        factory.Clock.Advance(s.Marketplace.AutoApproveAfter + TimeSpan.FromMinutes(1));
        await s.SendOkAsync(new AutoApproveWork(rejected.ContractId));
        (await s.ContractAsync(rejected)).Status.ShouldBe(JobContractStatus.WorkRejected);
        (await s.CountEventsAsync(nameof(WorkAutoApproved), rejected.ContractId)).ShouldBe(0);

        factory.Clock.Reset();
        var approved = await s.CompletedHireAsync();
        (await s.PostAsync(approved.Customer, approved, "approve-work")).EnsureSuccessStatusCode();
        await ShouldBeRefusedAsync(await s.PostAsync(approved.Customer, approved, "reject-work"), "JobContract.WorkNotCompleted");
    }

    [Fact]
    public async Task I_Reject_and_auto_approve_at_the_same_moment_only_one_wins()
    {
        for (var run = 0; run < 3; run++)
        {
            factory.Clock.Reset();
            var hire = await s.CompletedHireAsync();
            factory.Clock.Advance(s.Marketplace.AutoApproveAfter + TimeSpan.FromMinutes(1));

            var reject = s.PostAsync(hire.Customer, hire, "reject-work");
            var timer = s.SendWithRetryAsync(new AutoApproveWork(hire.ContractId));
            await Task.WhenAll(reject, timer);

            var contract = await s.ContractAsync(hire);
            if ((await reject).IsSuccessStatusCode)
            {
                contract.Status.ShouldBe(JobContractStatus.WorkRejected);
                (await s.CountEventsAsync(nameof(WorkAutoApproved), hire.ContractId)).ShouldBe(0);
            }
            else
            {
                (await reject).StatusCode.ShouldBe(HttpStatusCode.Conflict);
                contract.Status.ShouldBe(JobContractStatus.WorkApproved);
                (await s.CountEventsAsync(nameof(WorkRejected), hire.ContractId)).ShouldBe(0);
            }
        }
    }

    // ---- J. Dispute vs the P17 refund at the window end

    [Fact]
    public async Task J_A_dispute_inside_the_window_stops_the_refund_at_the_window_end()
    {
        var hire = await s.CompletedHireAsync();
        (await s.PostAsync(hire.Customer, hire, "reject-work")).EnsureSuccessStatusCode();
        factory.Clock.Advance(Window - TimeSpan.FromMinutes(1));
        await s.RaiseDisputeAsync(hire.Contractor, hire);

        factory.Clock.Advance(TimeSpan.FromMinutes(2));
        await s.SettleAsync(); // FreezeEscrow, then the P17 refund and the P22 close fire and do nothing

        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Disputed);
        (await s.PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Frozen);
        (await s.TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Assigned);
        s.MoneyMoved(await s.PaymentAsync(hire)).ShouldNotContain(m => m.Operation == FakePaymentGateway.RefundOperation);
    }

    [Fact]
    public async Task J_A_dispute_and_the_refund_at_the_same_moment_never_both_happen()
    {
        for (var run = 0; run < 3; run++)
        {
            factory.Clock.Reset();
            var hire = await s.CompletedHireAsync();
            (await s.PostAsync(hire.Customer, hire, "reject-work")).EnsureSuccessStatusCode();
            factory.Clock.Advance(Window - TimeSpan.FromSeconds(30)); // the dispute is still allowed; the refund not yet due

            var dispute = s.DisputeAsync(hire.Contractor, hire);
            var refund = s.SendWithRetryAsync(FullRefundFor(hire));
            await Task.WhenAll(dispute, refund);
            factory.Clock.Advance(TimeSpan.FromMinutes(1));
            await s.SettleAsync();

            (await dispute).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await s.PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Frozen);
        }
    }

    // ---- K. Dispute vs approve / auto-approve

    [Fact]
    public async Task K_After_a_dispute_neither_approval_nor_the_timer_releases_the_money()
    {
        var hire = await s.CompletedHireAsync();
        await s.RaiseDisputeAsync(hire.Customer, hire);

        await ShouldBeRefusedAsync(await s.PostAsync(hire.Customer, hire, "approve-work"), "JobContract.WorkNotCompleted");
        await ShouldBeRefusedAsync(await s.PostAsync(hire.Customer, hire, "request-revision"), "JobContract.WorkNotCompleted");
        factory.Clock.Advance(s.Marketplace.AutoApproveAfter + TimeSpan.FromMinutes(1));
        await s.SettleAsync();

        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Disputed);
        (await s.PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Frozen);
        (await s.PayoutAsync(hire)).ShouldBeNull();
    }

    [Fact]
    public async Task K_Approve_and_dispute_at_the_same_moment_only_one_wins()
    {
        for (var run = 0; run < 3; run++)
        {
            var hire = await s.CompletedHireAsync();

            var approve = s.PostAsync(hire.Customer, hire, "approve-work");
            var dispute = s.DisputeAsync(hire.Contractor, hire);
            await Task.WhenAll(approve, dispute);
            await s.SettleAsync();

            (new[] { await approve, await dispute }).Count(r => r.IsSuccessStatusCode).ShouldBe(1);
            var payment = await s.PaymentAsync(hire);
            payment.Status.ShouldBe((await approve).IsSuccessStatusCode ? EscrowPaymentStatus.Released : EscrowPaymentStatus.Frozen);
        }
    }

    // ---- L. One dispute per contract, one ruling

    [Fact]
    public async Task L_One_dispute_per_contract_and_one_ruling()
    {
        var hire = await s.CompletedHireAsync();
        var first = s.DisputeAsync(hire.Customer, hire);
        var second = s.DisputeAsync(hire.Contractor, hire);
        await Task.WhenAll(first, second);
        (new[] { (await first).StatusCode, (await second).StatusCode }).ShouldBe(
            [HttpStatusCode.OK, HttpStatusCode.Conflict], ignoreOrder: true);
        await ShouldBeRefusedAsync(await s.DisputeAsync(hire.Customer, hire), "Dispute.AlreadyExists");
        var disputeId = await factory.WithDbAsync(db => db.DisputeTickets.Where(d => d.JobContractId == hire.ContractId)
            .Select(d => d.Id).SingleAsync());

        var admin = await s.AdminAsync();
        var secondAdmin = await s.AdminAsync();
        var rulings = await Task.WhenAll(
            s.ResolveAsync(admin, disputeId, "ForContractor"), s.ResolveAsync(secondAdmin, disputeId, "ForCustomer"));
        rulings.Select(r => r.StatusCode).ShouldBe([HttpStatusCode.NoContent, HttpStatusCode.Conflict], ignoreOrder: true);
        await s.SettleAsync();

        await ShouldBeRefusedAsync(await s.ResolveAsync(admin, disputeId, "ForCustomer"), "Dispute.NotOpen");
        await ShouldBeRefusedAsync(await s.DisputeAsync(hire.Contractor, hire), "Dispute.AlreadyExists");
        (await factory.WithDbAsync(db => db.DisputeTickets.CountAsync(d => d.JobContractId == hire.ContractId))).ShouldBe(1);
        var payment = await s.PaymentAsync(hire);
        new[] { EscrowPaymentStatus.Released, EscrowPaymentStatus.Refunded }.ShouldContain(payment.Status);
        s.MoneyMoved(payment).Count(m => m.Operation is FakePaymentGateway.RefundOperation or FakePaymentGateway.PayoutOperation)
            .ShouldBe(1); // only the winning ruling moved money
    }

    // ---- M. Ruling before the freeze ran

    [Fact]
    public async Task M_A_ruling_before_the_escrow_was_frozen_still_moves_the_money_and_the_late_freeze_does_nothing()
    {
        var hire = await s.CompletedHireAsync();
        var disputeId = await s.RaiseDisputeAsync(hire.Customer, hire); // the outbox has not run: the escrow is still Funded
        var admin = await s.AdminAsync();
        (await s.ResolveAsync(admin, disputeId, "ForContractor")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await s.SettleAsync(); // FreezeEscrow (late), then release and payout

        var payment = await s.PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Released);
        (await s.CountEventsAsync(nameof(EscrowFrozen), payment.Id)).ShouldBe(0);
        (await s.PayoutAsync(hire))!.Status.ShouldBe(PayoutStatus.PaidOut);
        (await s.TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Completed);
        await ShouldBeRefusedAsync(await hire.Customer.PostAsJsonAsync($"/api/job-contracts/{hire.ContractId}/review-contractor",
            new ReviewRequest(5, null)), "Review.WorkNotApproved"); // no reviews after a dispute (D-122)
    }

    // ---- N. Money adds up; the ruling for the customer

    [Fact]
    public async Task N_A_split_of_33_33_at_50_percent_adds_up_and_the_fee_is_only_on_the_contractor_part()
    {
        var hire = await s.CompletedHireAsync(price: 33.33m);
        var disputeId = await s.RaiseDisputeAsync(hire.Customer, hire);
        await s.SettleAsync();
        (await s.ResolveAsync(await s.AdminAsync(), disputeId, "WithSplit", 50)).EnsureSuccessStatusCode();
        await s.SettleAsync();

        var payment = await s.PaymentAsync(hire);
        (payment.RefundAmount, payment.ContractorShareAmount).ShouldBe((16.66m, 16.67m));
        var payout = (await s.PayoutAsync(hire))!;
        (payout.GrossAmount, payout.PlatformFee, payout.NetAmount).ShouldBe((16.67m, 1.67m, 15.00m));
        (payment.RefundAmount + payout.PlatformFee + payout.NetAmount).ShouldBe(payment.Amount);
        s.MoneyMoved(payment).Skip(2).ShouldBe([(FakePaymentGateway.RefundOperation, 16.66m), (FakePaymentGateway.PayoutOperation, 15.00m)]);
    }

    [Fact]
    public async Task N_A_ruling_for_the_customer_refunds_in_full_penalizes_and_closes_the_task_which_can_be_reposted()
    {
        var hire = await s.CompletedHireAsync();
        var disputeId = await s.RaiseDisputeAsync(hire.Customer, hire);
        await s.SettleAsync();

        (await s.ResolveAsync(await s.AdminAsync(), disputeId, "ForCustomer")).EnsureSuccessStatusCode();
        await s.SettleAsync();

        var payment = await s.PaymentAsync(hire);
        payment.Status.ShouldBe(EscrowPaymentStatus.Refunded);
        s.MoneyMoved(payment).Last().ShouldBe((FakePaymentGateway.RefundOperation, Price));
        (await s.PayoutAsync(hire)).ShouldBeNull();
        var profile = await s.ProfileAsync(hire);
        profile.PenaltyCount.ShouldBe(1);
        profile.Penalties.ShouldHaveSingleItem().Reason.ShouldBe(PenaltyReason.LostDispute);
        (await s.SubjectsToAsync(hire.ContractorId)).ShouldContain("TaskMarket: You received a warning");
        (await s.TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Closed);
        await s.RepostAndPublishAgainAsync(hire);
    }

    // ---- O. Penalties

    [Fact]
    public async Task O_The_same_contract_never_creates_two_penalties_and_two_contracts_at_once_both_count()
    {
        var first = await s.FundedHireAsync();
        var second = await s.FundedHireAsync(sameContractorAs: first);
        (await s.PostAsync(first.Contractor, first, "withdraw")).EnsureSuccessStatusCode();
        (await s.PostAsync(second.Contractor, second, "withdraw")).EnsureSuccessStatusCode();

        // Both penalties at the same moment (two outbox workers), each sent twice.
        await Task.WhenAll(
            s.SendWithRetryAsync(new PenalizeContractor(first.ProfileId, first.ContractId)),
            s.SendWithRetryAsync(new PenalizeContractor(second.ProfileId, second.ContractId)));
        await s.SettleAsync();
        await s.SendOkAsync(new PenalizeContractor(first.ProfileId, first.ContractId));

        var profile = await s.ProfileAsync(first);
        profile.PenaltyCount.ShouldBe(2);
        profile.Penalties.Select(p => p.JobContractId).ShouldBe([first.ContractId, second.ContractId], ignoreOrder: true);
        profile.Penalties.Select(p => p.Number).ShouldBe([1, 2], ignoreOrder: true);
        (await s.FinesAsync(first)).ShouldHaveSingleItem().Amount.ShouldBe(s.Marketplace.ContractorFineAmount);
    }

    [Fact]
    public async Task O_A_contract_without_the_contractors_fault_gives_no_penalty()
    {
        var hire = await s.FundedHireAsync();
        (await s.PostAsync(hire.Customer, hire, "cancel")).EnsureSuccessStatusCode();
        await s.SettleAsync();

        await s.SendOkAsync(new PenalizeContractor(hire.ProfileId, hire.ContractId));

        (await s.ProfileAsync(hire)).PenaltyCount.ShouldBe(0);
    }

    // ---- P. Fines taken from payouts

    [Fact]
    public async Task P_Two_payouts_at_the_same_moment_take_an_open_fine_once()
    {
        var fined = await s.FundedHireAsync();
        await s.SetPenaltyCountAsync(fined, 1);
        (await s.PostAsync(fined.Contractor, fined, "withdraw")).EnsureSuccessStatusCode();
        await s.SettleAsync();
        var a = await s.CompletedHireAsync(sameContractorAs: fined);
        var b = await s.CompletedHireAsync(sameContractorAs: fined);
        (await s.PostAsync(a.Customer, a, "approve-work")).EnsureSuccessStatusCode();
        (await s.PostAsync(b.Customer, b, "approve-work")).EnsureSuccessStatusCode();
        await s.SendOkAsync(new ReleaseEscrowFunds(a.ContractId));
        await s.SendOkAsync(new ReleaseEscrowFunds(b.ContractId));
        var escrowA = await s.PaymentAsync(a);
        var escrowB = await s.PaymentAsync(b);

        await Task.WhenAll(
            s.SendWithRetryAsync(new PayoutContractor(escrowA.Id, 1)), s.SendWithRetryAsync(new PayoutContractor(escrowB.Id, 1)));
        await s.SettleAsync();

        var payouts = new[] { (await s.PayoutAsync(a))!, (await s.PayoutAsync(b))! };
        payouts.Sum(p => p.FineDeducted).ShouldBe(s.Marketplace.ContractorFineAmount);
        payouts.Select(p => p.NetAmount).ShouldBe([40m, 90m], ignoreOrder: true);
        payouts.ShouldAllBe(p => p.Status == PayoutStatus.PaidOut);
        (await s.FinesAsync(fined)).Single().Status.ShouldBe(ContractorFineStatus.Paid);
    }

    [Fact]
    public async Task P_A_fine_larger_than_the_payout_leaves_it_at_zero_with_no_gateway_call_and_shows_the_rest_open()
    {
        var fined = await s.FundedHireAsync();
        await s.SetPenaltyCountAsync(fined, 1);
        (await s.PostAsync(fined.Contractor, fined, "withdraw")).EnsureSuccessStatusCode();
        await s.SettleAsync();

        var small = await s.CompletedHireAsync(price: 20m, sameContractorAs: fined);
        (await s.PostAsync(small.Customer, small, "approve-work")).EnsureSuccessStatusCode();
        await s.SettleAsync();

        var payout = (await s.PayoutAsync(small))!;
        (payout.PlatformFee, payout.FineDeducted, payout.NetAmount, payout.Status).ShouldBe((2m, 18m, 0m, PayoutStatus.PaidOut));
        s.MoneyMoved(await s.PaymentAsync(small)).ShouldNotContain(m => m.Operation == FakePaymentGateway.PayoutOperation);
        (await small.Contractor.GetFromJsonAsync<ContractorProfileDto>("/api/contractor-profiles/me"))!.OpenFineAmount
            .ShouldBe(s.Marketplace.ContractorFineAmount - 18m);
    }

    // ---- Q. Suspension

    [Fact]
    public async Task Q_Suspension_cancels_far_funded_jobs_keeps_started_and_near_ones_and_blocks_only_new_work()
    {
        var far = await s.FundedHireAsync(scheduledIn: TimeSpan.FromDays(7));
        var near = await s.FundedHireAsync(scheduledIn: TimeSpan.FromHours(12), sameContractorAs: far);
        var started = await s.FundedHireAsync(scheduledIn: TimeSpan.FromDays(7), sameContractorAs: far);
        (await s.PostAsync(started.Contractor, started, "start-work")).EnsureSuccessStatusCode();
        var unpaid = await s.HireAsync(sameContractorAs: far);
        var cause = await s.FundedHireAsync(sameContractorAs: far);
        var (offering, _) = await factory.CreateCustomerAsync();
        var openOfferId = await SendOfferAsync(offering, far.ProfileId);
        await s.SetPenaltyCountAsync(far, 5);

        (await s.PostAsync(cause.Contractor, cause, "withdraw")).EnsureSuccessStatusCode(); // the 6th penalty
        await s.SettleAsync();

        var profile = await s.ProfileAsync(far);
        profile.IsSuspended.ShouldBeTrue();
        (await s.ContractAsync(far)).Status.ShouldBe(JobContractStatus.CancelledForSuspension);
        (await s.PaymentAsync(far)).Status.ShouldBe(EscrowPaymentStatus.Refunded);
        (await s.TaskAsync(far)).Status.ShouldBe(TaskItemStatus.Draft);
        (await s.SubjectsToAsync(far.CustomerId)).ShouldContain("TaskMarket: Your job was cancelled");
        (await s.ContractAsync(near)).Status.ShouldBe(JobContractStatus.Funded);
        (await s.ContractAsync(started)).Status.ShouldBe(JobContractStatus.WorkStarted);
        (await s.SubjectsToAsync(far.ContractorId)).ShouldContain("TaskMarket: Your account is suspended");

        // He keeps his login and finishes the kept jobs (account_valid stays true, D-125).
        await factory.LoginAsync(far.Contractor, await s.EmailOfAsync(far.ContractorId));
        (await s.PostAsync(far.Contractor, near, "start-work")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // No new work: no payment of an unpaid hire, no direct offer to him, no accepting an offer.
        await ShouldBeRefusedAsync(await far.Contractor.PostAsync($"/api/direct-offers/{openOfferId}/accept", null),
            "ContractorProfile.Suspended");
        await ShouldBeRefusedAsync(await unpaid.Customer.PostAsJsonAsync($"/api/job-contracts/{unpaid.ContractId}/authorize-payment",
            new AuthorizePaymentMethodRequest("fake-token")), "ContractorProfile.Suspended");
        var (customer, _) = await factory.CreateCustomerAsync();
        await ShouldBeRefusedAsync(await TrySendOfferAsync(customer, far.ProfileId), "ContractorProfile.NotAvailable");

        // An Admin may cancel a kept job by hand (full refund), and only an Admin lifts the suspension.
        var admin = await s.AdminAsync();
        (await admin.PostAsync($"/api/admin/job-contracts/{started.ContractId}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await s.SettleAsync();
        (await s.PaymentAsync(started)).Status.ShouldBe(EscrowPaymentStatus.Refunded);
        (await s.ContractAsync(started)).CancelledByAdminAccountId.ShouldNotBeNull();
        (await far.Contractor.PostAsync($"/api/admin/contractor-profiles/{far.ProfileId}/lift-suspension", null)).StatusCode
            .ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PostAsync($"/api/admin/contractor-profiles/{far.ProfileId}/lift-suspension", null)).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
        await s.SettleAsync();
        (await s.ProfileAsync(far)).IsSuspended.ShouldBeFalse();
        (await s.ProfileAsync(far)).PenaltyCount.ShouldBe(6);
        (await s.SubjectsToAsync(far.ContractorId)).ShouldContain("TaskMarket: Your suspension was lifted");
        await ShouldBeRefusedAsync(await admin.PostAsync($"/api/admin/job-contracts/{near.ContractId}/cancel", null),
            "JobContract.ContractorNotSuspended");
    }

    [Fact]
    public async Task Q_A_StartWork_at_the_same_moment_as_the_sweep_is_kept_or_refunded_never_both()
    {
        for (var run = 0; run < 3; run++)
        {
            var hire = await s.FundedHireAsync();
            await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE ContractorProfiles SET IsSuspended = 1, SuspendedAtUtc = {factory.Clock.UtcNow} WHERE Id = {hire.ProfileId}"));

            var start = s.PostAsync(hire.Contractor, hire, "start-work");
            var sweep = s.SendWithRetryAsync(new CancelContractsForSuspension(hire.ProfileId));
            await Task.WhenAll(start, sweep);
            await s.SettleAsync();

            var contract = await s.ContractAsync(hire);
            var payment = await s.PaymentAsync(hire);
            if ((await start).IsSuccessStatusCode)
            {
                contract.Status.ShouldBe(JobContractStatus.WorkStarted);
                payment.Status.ShouldBe(EscrowPaymentStatus.Funded);
            }
            else
            {
                contract.Status.ShouldBe(JobContractStatus.CancelledForSuspension);
                payment.Status.ShouldBe(EscrowPaymentStatus.Refunded);
            }
        }
    }

    [Fact]
    public async Task Q_A_payment_that_lands_after_the_suspension_is_cancelled_by_the_same_rule()
    {
        var hire = await s.HireAsync(scheduledIn: TimeSpan.FromDays(7));
        (await hire.Customer.PostAsJsonAsync($"/api/job-contracts/{hire.ContractId}/authorize-payment",
            new AuthorizePaymentMethodRequest("fake-token"))).EnsureSuccessStatusCode(); // capture not run yet
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE ContractorProfiles SET IsSuspended = 1, SuspendedAtUtc = {factory.Clock.UtcNow} WHERE Id = {hire.ProfileId}"));

        await s.SettleAsync(); // capture → funded → ContractMarkedFunded → sweep → cancelled and refunded

        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.CancelledForSuspension);
        (await s.PaymentAsync(hire)).Status.ShouldBe(EscrowPaymentStatus.Refunded);
        (await s.TaskAsync(hire)).Status.ShouldBe(TaskItemStatus.Draft);
    }

    private async Task<HttpResponseMessage> TrySendOfferAsync(HttpClient customer, Guid profileId)
    {
        var task = await customer.PostAsJsonAsync("/api/tasks", new TaskDraftRequest("Paint", null, Plumbing, "Oslo", "Street 2", "2",
            null, factory.Clock.UtcNow.AddDays(5), null, null));
        var taskId = (await task.Content.ReadFromJsonAsync<CreateTaskDraftResponse>())!.TaskId;
        return await customer.PostAsJsonAsync($"/api/tasks/{taskId}/direct-offers",
            new SendDirectOfferRequest(profileId, 50m, factory.Clock.UtcNow.AddDays(5)));
    }

    private async Task<Guid> SendOfferAsync(HttpClient customer, Guid profileId)
    {
        var response = await TrySendOfferAsync(customer, profileId);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SendDirectOfferResponse>())!.DirectOfferId;
    }

    // ---- Rules of the endpoints

    [Fact]
    public async Task Dispute_endpoints_check_the_party_the_state_and_the_input()
    {
        var hire = await s.FundedHireAsync();
        await ShouldBeRefusedAsync(await s.DisputeAsync(hire.Customer, hire), "JobContract.CannotDispute"); // not completed
        (await s.PostAsync(hire.Contractor, hire, "start-work")).EnsureSuccessStatusCode();
        (await s.PostAsync(hire.Contractor, hire, "complete-work")).EnsureSuccessStatusCode();

        var (stranger, _) = await factory.CreateCustomerAsync("stranger");
        await ShouldBeProblemAsync(await s.DisputeAsync(stranger, hire), HttpStatusCode.Forbidden, "JobContract.NotParticipant");
        await ShouldBeProblemAsync(await s.DisputeAsync(hire.Customer, hire, " "), HttpStatusCode.BadRequest);
        await ShouldBeProblemAsync(await s.DisputeAsync(hire.Customer, hire, "x", "ftp://files.example/a"), HttpStatusCode.BadRequest);
        await ShouldBeProblemAsync(await s.PostAsync(hire.Contractor, hire, "reject-work"), HttpStatusCode.Forbidden); // Customer only

        var disputeId = await s.RaiseDisputeAsync(hire.Customer, hire);
        await ShouldBeProblemAsync(await stranger.GetAsync($"/api/disputes/{disputeId}"), HttpStatusCode.Forbidden, "Dispute.NotParticipant");
        await ShouldBeProblemAsync(await stranger.PostAsJsonAsync($"/api/disputes/{disputeId}/evidence",
            new DisputeEvidenceRequest("me too", null)), HttpStatusCode.Forbidden, "Dispute.NotParticipant");
        (await hire.Customer.GetAsync("/api/admin/disputes")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.ResolveAsync(hire.Customer, disputeId, "ForCustomer")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var admin = await s.AdminAsync();
        await ShouldBeProblemAsync(await s.ResolveAsync(admin, disputeId, "WithSplit"), HttpStatusCode.BadRequest); // no percent
        await ShouldBeProblemAsync(await s.ResolveAsync(admin, disputeId, "WithSplit", 100), HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync($"/api/admin/disputes/{disputeId}/resolve", new { outcome = "ForCustomer", note = "" }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.GetAsync("/api/admin/disputes?status=Nope")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.GetFromJsonAsync<PagedResult<DisputeDto>>("/api/admin/disputes?status=All&pageSize=100"))!.Items
            .ShouldContain(d => d.Id == disputeId);
        await ShouldBeProblemAsync(await admin.GetAsync($"/api/admin/disputes/{Guid.NewGuid()}"), HttpStatusCode.NotFound, "Dispute.NotFound");
        (await s.ContractAsync(hire)).Status.ShouldBe(JobContractStatus.Disputed); // nothing above changed it
    }

    // ---- R. Reconciliation knows the 4c states

    [Fact]
    public async Task R_Reconciliation_reports_a_frozen_escrow_without_a_dispute_and_a_ruling_whose_money_did_not_move()
    {
        var notDisputed = await s.CompletedHireAsync();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE EscrowPayments SET Status = 'Frozen' WHERE JobContractId = {notDisputed.ContractId}"));

        var ruled = await s.CompletedHireAsync();
        var disputeId = await s.RaiseDisputeAsync(ruled.Customer, ruled);
        await s.SettleAsync();
        (await s.ResolveAsync(await s.AdminAsync(), disputeId, "ForCustomer")).EnsureSuccessStatusCode(); // outbox not run: still Frozen

        var fine = await s.CompletedHireAsync(); // a disputed contract with a Frozen escrow is fine
        await s.RaiseDisputeAsync(fine.Contractor, fine);
        await factory.DrainOutboxAsync();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE EscrowPayments SET Status = 'Frozen' WHERE JobContractId = {ruled.ContractId}")); // undo the refund the outbox started
        factory.Clock.Advance(TimeSpan.FromHours(2));

        (await s.ReconcileAsync()).IsError.ShouldBeFalse();

        var alert = factory.Emails.SentTo(TaskMarketApiFactory.AdminEmail).Last(m => m.Subject == AdminAlertSubject).TextBody;
        alert.ShouldContain($"contract {notDisputed.ContractId}");
        alert.ShouldContain($"contract {ruled.ContractId}");
        alert.ShouldContain("the ruling did not move the money");
        alert.ShouldNotContain($"contract {fine.ContractId}");
    }
}

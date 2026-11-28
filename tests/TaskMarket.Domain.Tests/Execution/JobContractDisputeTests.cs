using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Domain.Tests.Execution;

/// <summary>Rows 2.18, 2.19, 2.21, 2.22 on JobContract and DisputeTicket, and the suspension cancel (D-119 … D-122, D-125).</summary>
public class JobContractDisputeTests
{
    private const decimal Price = 100m;
    private static readonly DateTime Now = new(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Window = TimeSpan.FromHours(48);

    private static JobContract Completed()
    {
        var contract = JobContract.Hire(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Price, Now.AddDays(1),
            HireSource.DirectOffer, Guid.NewGuid(), TimeSpan.FromHours(24), Now).Value;
        contract.MarkFunded(Guid.NewGuid(), contract.Id, true, Price, TimeSpan.FromHours(2), Now);
        contract.StartWork(Now);
        contract.CompleteWork(TimeSpan.FromHours(48), Now);
        contract.ClearDomainEvents();
        return contract;
    }

    private static JobContract Rejected()
    {
        var contract = Completed();
        contract.RejectWork(Window, Now).IsError.ShouldBeFalse();
        contract.ClearDomainEvents();
        return contract;
    }

    private static (JobContract Contract, DisputeTicket Ticket) Disputed(JobContract? contract = null, bool byContractor = false)
    {
        contract ??= Completed();
        var ticket = DisputeTicket.Raise(contract, byContractor ? contract.ContractorAccountId : contract.CustomerAccountId,
            "Not what we agreed", ["https://photos.example/1.jpg"], Now).Value;
        contract.MarkDisputed(ticket.Id, Now).IsError.ShouldBeFalse();
        contract.ClearDomainEvents();
        ticket.ClearDomainEvents();
        return (contract, ticket);
    }

    // ---- 2.18 RejectWork

    [Fact]
    public void Given_completed_When_RejectWork_Then_WorkRejected_with_the_dispute_deadline()
    {
        var contract = Completed();

        contract.RejectWork(Window, Now).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.WorkRejected);
        contract.DisputeWindowEndsAtUtc.ShouldBe(Now + Window);
        contract.AutoApproveAtUtc.ShouldBeNull();
        contract.IsActive.ShouldBeFalse();
        contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<WorkRejected>().DisputeWindowEndsAtUtc.ShouldBe(Now + Window);
    }

    // I: reject vs auto-approve (owner rule 2).
    [Fact]
    public void Given_rejected_When_the_old_auto_approve_timer_fires_Then_nothing_happens()
    {
        var contract = Rejected();

        contract.AutoApproveWork(Now.AddDays(3)).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.WorkRejected);
        contract.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_approved_or_not_completed_When_RejectWork_Then_WorkNotCompleted()
    {
        var approved = Completed();
        approved.AutoApproveWork(Now.AddDays(3));
        approved.RejectWork(Window, Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotCompleted);

        Rejected().RejectWork(Window, Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotCompleted);
    }

    // D-119: no dispute in time → the rejection stands: full refund, task closed.
    [Fact]
    public void Given_rejected_When_the_window_ends_Then_the_rejection_stands_and_a_full_refund_is_due()
    {
        var contract = Rejected();

        contract.RejectionStandsAt(Now + Window - TimeSpan.FromSeconds(1)).ShouldBeFalse();
        contract.IsFullRefundDueAt(Now + Window - TimeSpan.FromSeconds(1)).ShouldBeFalse();
        contract.RejectionStandsAt(Now + Window).ShouldBeTrue();
        contract.IsFullRefundDueAt(Now + Window).ShouldBeTrue();
        contract.HasEndedWithoutApprovalAt(Now + Window).ShouldBeTrue();
    }

    // ---- 2.19 / 2.21 dispute on the contract

    [Fact]
    public void Given_completed_or_rejected_in_time_When_disputed_Then_Disputed_and_auto_approve_stops()
    {
        var (fromCompleted, _) = Disputed();
        fromCompleted.Status.ShouldBe(JobContractStatus.Disputed);
        fromCompleted.AutoApproveAtUtc.ShouldBeNull();
        fromCompleted.IsActive.ShouldBeTrue();

        var (fromRejected, _) = Disputed(Rejected(), byContractor: true);
        fromRejected.Status.ShouldBe(JobContractStatus.Disputed);
        fromRejected.IsFullRefundDueAt(Now.AddDays(10)).ShouldBeFalse(); // J: no P17 refund for a disputed contract
    }

    // K: dispute vs approve / auto-approve / revision.
    [Fact]
    public void Given_disputed_When_approved_auto_approved_or_revision_Then_refused_or_nothing()
    {
        var (contract, _) = Disputed();

        contract.ApproveWork(Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotCompleted);
        contract.RequestRevision(3, Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotCompleted);
        contract.AutoApproveWork(Now.AddDays(5)).IsError.ShouldBeFalse();
        contract.RejectWork(Window, Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotCompleted);
        contract.Status.ShouldBe(JobContractStatus.Disputed);
        contract.DomainEvents.ShouldBeEmpty();
    }

    // J: a dispute after the window → refused.
    [Fact]
    public void Given_rejected_and_the_window_over_When_dispute_Then_DisputeWindowClosed()
    {
        var contract = Rejected();

        contract.EnsureCanBeDisputed(Now + Window).FirstError.ShouldBe(DomainErrors.JobContract.DisputeWindowClosed);
        contract.MarkDisputed(Guid.NewGuid(), Now + Window).FirstError.ShouldBe(DomainErrors.JobContract.DisputeWindowClosed);
    }

    // L: P18's MarkContractDisputed after RaiseDispute, or after the ruling, does nothing.
    [Fact]
    public void Given_disputed_or_resolved_When_MarkContractDisputed_again_Then_nothing_happens()
    {
        var (contract, ticket) = Disputed();
        contract.MarkDisputed(ticket.Id, Now).IsError.ShouldBeFalse();
        contract.RecordDisputeRuling(DisputeOutcome.ForCustomer, null, Now).IsError.ShouldBeFalse();
        contract.MarkDisputed(ticket.Id, Now).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.DisputeResolved);
        contract.DomainEvents.ShouldBeEmpty();
        contract.EnsureCanBeDisputed(Now).FirstError.ShouldBe(DomainErrors.Dispute.AlreadyExists);
    }

    [Fact]
    public void Given_funded_or_started_When_dispute_Then_CannotDispute()
    {
        var started = JobContract.Hire(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Price, Now.AddDays(1),
            HireSource.DirectOffer, Guid.NewGuid(), TimeSpan.FromHours(24), Now).Value;
        started.EnsureCanBeDisputed(Now).FirstError.ShouldBe(DomainErrors.JobContract.CannotDispute);
    }

    // ---- 2.22 ruling on the contract

    [Theory]
    [InlineData(DisputeOutcome.ForContractor, true, false, false)]
    [InlineData(DisputeOutcome.ForCustomer, false, true, true)]
    [InlineData(DisputeOutcome.WithSplit, false, false, true)]
    public void Given_ruling_When_recorded_Then_the_contract_knows_what_follows(
        DisputeOutcome outcome, bool release, bool fullRefund, bool closeTask)
    {
        var (contract, _) = Disputed();

        contract.RecordDisputeRuling(outcome, outcome == DisputeOutcome.WithSplit ? 70 : null, Now).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.DisputeResolved);
        contract.DisputeOutcome.ShouldBe(outcome);
        contract.IsReleaseDue.ShouldBe(release);
        contract.IsFullRefundDueAt(Now).ShouldBe(fullRefund);
        contract.HasEndedWithoutApprovalAt(Now).ShouldBe(closeTask);
        contract.IsDisputeRuling.ShouldBeTrue();
        contract.DisputeContractorPercent.ShouldBe(outcome == DisputeOutcome.WithSplit ? 70 : null);
        contract.DomainEvents.ShouldBeEmpty(); // the DisputeTicket raises the §7 event (D-122)
    }

    [Fact]
    public void Given_not_disputed_When_ruling_recorded_Then_NotDisputed()
    {
        Completed().RecordDisputeRuling(DisputeOutcome.ForContractor, null, Now).FirstError
            .ShouldBe(DomainErrors.JobContract.NotDisputed);
    }

    // ---- DisputeTicket

    [Fact]
    public void Given_contract_When_RaiseDispute_Then_DisputeRaised_with_the_first_evidence()
    {
        var contract = Completed();

        var ticket = DisputeTicket.Raise(contract, contract.ContractorAccountId, "  The customer is not answering  ",
            ["https://chat.example/1", "https://chat.example/1"], Now).Value;

        ticket.Status.ShouldBe(DisputeStatus.Open);
        ticket.RaisedBy.ShouldBe(DisputeSide.Contractor);
        var evidence = ticket.Evidence.ShouldHaveSingleItem();
        evidence.Text.ShouldBe("The customer is not answering");
        evidence.Urls.ShouldBe(["https://chat.example/1"]);
        ticket.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DisputeRaised>().RaisedBy.ShouldBe(DisputeSide.Contractor);
    }

    [Fact]
    public void Given_bad_input_or_a_stranger_When_RaiseDispute_or_AddEvidence_Then_refused()
    {
        var contract = Completed();

        DisputeTicket.Raise(contract, Guid.NewGuid(), "x", null, Now).FirstError.ShouldBe(DomainErrors.Dispute.NotParticipant);
        DisputeTicket.Raise(contract, contract.CustomerAccountId, " ", null, Now).FirstError.ShouldBe(DomainErrors.Dispute.TextRequired);
        DisputeTicket.Raise(contract, contract.CustomerAccountId, new string('x', DisputeTicket.MaxTextLength + 1), null, Now)
            .FirstError.ShouldBe(DomainErrors.Dispute.TextTooLong);
        DisputeTicket.Raise(contract, contract.CustomerAccountId, "x", ["ftp://files.example/a"], Now).FirstError
            .ShouldBe(DomainErrors.Dispute.InvalidUrl);
        DisputeTicket.Raise(contract, contract.CustomerAccountId, "x",
            Enumerable.Range(0, DisputeTicket.MaxUrls + 1).Select(i => $"https://e.example/{i}"), Now).FirstError
            .ShouldBe(DomainErrors.Dispute.TooManyUrls);

        var (_, ticket) = Disputed(contract);
        ticket.AddEvidence(Guid.NewGuid(), "x", null, Now).FirstError.ShouldBe(DomainErrors.Dispute.NotParticipant);
    }

    [Fact]
    public void Given_open_dispute_When_the_other_side_adds_evidence_Then_DisputeEvidenceAdded()
    {
        var (contract, ticket) = Disputed();

        ticket.AddEvidence(contract.ContractorAccountId, "Here is my side", ["https://photos.example/after.jpg"], Now).IsError
            .ShouldBeFalse();

        ticket.Evidence.Count.ShouldBe(2);
        ticket.Evidence.Last().Side.ShouldBe(DisputeSide.Contractor);
        ticket.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DisputeEvidenceAdded>();
    }

    [Fact]
    public void Given_open_dispute_When_resolved_Then_the_event_of_the_outcome()
    {
        var admin = Guid.NewGuid();

        var (_, forContractor) = Disputed();
        forContractor.Resolve(DisputeOutcome.ForContractor, null, admin, "Work matches the photos", Now).IsError.ShouldBeFalse();
        forContractor.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DisputeResolvedForContractor>();
        forContractor.Status.ShouldBe(DisputeStatus.ResolvedForContractor);

        var (_, forCustomer) = Disputed();
        forCustomer.Resolve(DisputeOutcome.ForCustomer, null, admin, "Not done", Now).IsError.ShouldBeFalse();
        forCustomer.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DisputeResolvedForCustomer>();

        var (_, split) = Disputed();
        split.Resolve(DisputeOutcome.WithSplit, 70, admin, "Mostly done", Now).IsError.ShouldBeFalse();
        split.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DisputeResolvedWithSplit>().ContractorPercent.ShouldBe(70);
        split.ResolvedByAdminAccountId.ShouldBe(admin);
        split.ResolutionNote.ShouldBe("Mostly done");
    }

    // L: resolved once only; split percent 1..99 (§9).
    [Theory]
    [InlineData(DisputeOutcome.WithSplit, null)]
    [InlineData(DisputeOutcome.WithSplit, 0)]
    [InlineData(DisputeOutcome.WithSplit, 100)]
    [InlineData(DisputeOutcome.ForCustomer, 50)]
    public void Given_bad_percent_When_resolved_Then_InvalidContractorPercent(DisputeOutcome outcome, int? percent)
    {
        var (_, ticket) = Disputed();

        ticket.Resolve(outcome, percent, Guid.NewGuid(), "note", Now).FirstError.ShouldBe(DomainErrors.Dispute.InvalidContractorPercent);
    }

    [Fact]
    public void Given_resolved_dispute_When_resolved_again_or_evidence_added_Then_NotOpen()
    {
        var (contract, ticket) = Disputed();
        ticket.Resolve(DisputeOutcome.ForCustomer, null, Guid.NewGuid(), "note", Now);

        ticket.Resolve(DisputeOutcome.ForContractor, null, Guid.NewGuid(), "note", Now).FirstError.ShouldBe(DomainErrors.Dispute.NotOpen);
        ticket.AddEvidence(contract.CustomerAccountId, "late", null, Now).FirstError.ShouldBe(DomainErrors.Dispute.NotOpen);
        ticket.Resolve(DisputeOutcome.ForCustomer, null, Guid.NewGuid(), " ", Now).FirstError.ShouldBe(DomainErrors.Dispute.NotOpen);
    }

    // ---- D-125 cancel for suspension

    [Fact]
    public void Given_contract_after_funding_When_cancelled_for_suspension_Then_full_refund_due_and_not_active()
    {
        var contract = Completed();
        var admin = Guid.NewGuid();

        contract.CancelForSuspension(admin, Now).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.CancelledForSuspension);
        contract.IsFullRefundDueAt(Now).ShouldBeTrue();
        contract.HasEndedWithoutApprovalAt(Now).ShouldBeFalse(); // the task goes back to Draft, not Closed
        contract.IsActive.ShouldBeFalse();
        contract.AutoApproveWork(Now.AddDays(5)).IsError.ShouldBeFalse();
        contract.Status.ShouldBe(JobContractStatus.CancelledForSuspension);
        contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractCancelledForSuspension>().CancelledByAdminAccountId.ShouldBe(admin);

        var (disputed, _) = Disputed();
        disputed.CancelForSuspension(admin, Now).FirstError.ShouldBe(DomainErrors.JobContract.CannotCancel);
    }
}

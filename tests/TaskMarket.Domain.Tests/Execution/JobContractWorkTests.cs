using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Domain.Tests.Execution;

/// <summary>Rows 2.13 to 2.17 and the JobContract rules of spec section 9 for them (Phase 3b, D-095, D-096, D-104).</summary>
public class JobContractWorkTests
{
    private const decimal Price = 150m;
    private const int MaxRevisions = 3;
    private static readonly DateTime Now = new(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan AutoApproveAfter = TimeSpan.FromHours(48);

    internal static JobContract Funded()
    {
        var contract = JobContract.Hire(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Price, Now.AddDays(7),
            HireSource.DirectOffer, Guid.NewGuid(), TimeSpan.FromHours(24), Now).Value;
        contract.MarkFunded(Guid.NewGuid(), contract.Id, escrowIsFunded: true, Price, TimeSpan.FromHours(2), Now);
        contract.ClearDomainEvents();
        return contract;
    }

    private static JobContract Started()
    {
        var contract = Funded();
        contract.StartWork(Now);
        contract.ClearDomainEvents();
        return contract;
    }

    private static JobContract Completed(DateTime? at = null)
    {
        var contract = Started();
        contract.CompleteWork(AutoApproveAfter, at ?? Now);
        contract.ClearDomainEvents();
        return contract;
    }

    internal static JobContract Approved()
    {
        var contract = Completed();
        contract.ApproveWork(Now);
        contract.ClearDomainEvents();
        return contract;
    }

    // 2.13 Contractor StartWork -> WorkStarted
    [Fact]
    public void Given_funded_contract_When_StartWork_Then_WorkStarted()
    {
        var contract = Funded();

        contract.StartWork(Now).IsError.ShouldBeFalse();

        var evt = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<WorkStarted>();
        evt.JobContractId.ShouldBe(contract.Id);
        evt.CustomerAccountId.ShouldBe(contract.CustomerAccountId);
        contract.Status.ShouldBe(JobContractStatus.WorkStarted);
        contract.WorkStartedAtUtc.ShouldBe(Now);
    }

    // Rule: StartWork only when escrow is funded and work has not started.
    [Fact]
    public void Given_unfunded_contract_When_StartWork_Then_NotFunded()
    {
        var contract = JobContract.Hire(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Price, Now.AddDays(7),
            HireSource.Bid, Guid.NewGuid(), TimeSpan.FromHours(24), Now).Value;

        contract.StartWork(Now).FirstError.ShouldBe(DomainErrors.JobContract.NotFunded);
        contract.Status.ShouldBe(JobContractStatus.AwaitingPayment);
    }

    [Fact]
    public void Given_cancelled_hire_When_StartWork_Then_NotFunded()
    {
        var contract = JobContract.Hire(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Price, Now.AddDays(7),
            HireSource.Bid, Guid.NewGuid(), TimeSpan.FromHours(24), Now).Value;
        contract.CancelHire(escrowFunded: false, Now.AddDays(2));

        contract.StartWork(Now.AddDays(2)).FirstError.ShouldBe(DomainErrors.JobContract.NotFunded);
    }

    [Fact]
    public void Given_started_completed_or_approved_contract_When_StartWork_Then_WorkAlreadyStarted()
    {
        Started().StartWork(Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkAlreadyStarted);
        Completed().StartWork(Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkAlreadyStarted);
        Approved().StartWork(Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkAlreadyStarted);
    }

    // 2.14 Contractor CompleteWork -> WorkCompleted (P16 deadline fixed on the contract, D-096)
    [Fact]
    public void Given_started_contract_When_CompleteWork_Then_WorkCompleted_with_auto_approve_time()
    {
        var contract = Started();

        contract.CompleteWork(AutoApproveAfter, Now).IsError.ShouldBeFalse();

        var evt = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<WorkCompleted>();
        evt.AutoApproveAtUtc.ShouldBe(Now + AutoApproveAfter);
        evt.RevisionCount.ShouldBe(0);
        contract.Status.ShouldBe(JobContractStatus.WorkCompleted);
        contract.WorkCompletedAtUtc.ShouldBe(Now);
        contract.AutoApproveAtUtc.ShouldBe(Now + AutoApproveAfter);
    }

    [Fact]
    public void Given_contract_not_in_progress_When_CompleteWork_Then_WorkNotStarted()
    {
        Funded().CompleteWork(AutoApproveAfter, Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotStarted);
        Completed().CompleteWork(AutoApproveAfter, Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotStarted);
        Approved().CompleteWork(AutoApproveAfter, Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotStarted);
    }

    // 2.15 Customer ApproveWork -> WorkApproved
    [Fact]
    public void Given_completed_work_When_ApproveWork_Then_WorkApproved()
    {
        var contract = Completed();

        contract.ApproveWork(Now.AddHours(1)).IsError.ShouldBeFalse();

        var evt = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<WorkApproved>();
        evt.Price.ShouldBe(Price);
        evt.ContractorProfileId.ShouldBe(contract.ContractorProfileId);
        contract.Status.ShouldBe(JobContractStatus.WorkApproved);
        contract.ApprovedAtUtc.ShouldBe(Now.AddHours(1));
        contract.ApprovedAutomatically.ShouldBeFalse();
        contract.AutoApproveAtUtc.ShouldBeNull();
        contract.IsActive.ShouldBeTrue();
    }

    [Fact]
    public void Given_work_not_completed_or_already_approved_When_ApproveWork_Then_WorkNotCompleted()
    {
        Started().ApproveWork(Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotCompleted);
        Approved().ApproveWork(Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotCompleted);
    }

    // 2.16 System AutoApproveWork -> WorkAutoApproved
    [Fact]
    public void Given_completed_work_at_the_deadline_When_AutoApproveWork_Then_WorkAutoApproved()
    {
        var contract = Completed();

        contract.AutoApproveWork(Now + AutoApproveAfter).IsError.ShouldBeFalse();

        contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<WorkAutoApproved>().JobContractId.ShouldBe(contract.Id);
        contract.Status.ShouldBe(JobContractStatus.WorkApproved);
        contract.ApprovedAutomatically.ShouldBeTrue();
    }

    // A: the timer fires after the customer already approved -> nothing happens.
    [Fact]
    public void Given_customer_already_approved_When_AutoApproveWork_Then_nothing_happens()
    {
        var contract = Approved();

        contract.AutoApproveWork(Now + AutoApproveAfter).IsError.ShouldBeFalse();

        contract.DomainEvents.ShouldBeEmpty();
        contract.ApprovedAutomatically.ShouldBeFalse();
    }

    // B: a timer from before a revision fires while the second completion waits -> too early for it (D-096).
    [Fact]
    public void Given_timer_of_an_earlier_completion_When_AutoApproveWork_Then_nothing_happens_until_the_new_deadline()
    {
        var contract = Completed(Now);
        contract.RequestRevision(MaxRevisions, Now.AddHours(1));
        var secondCompletion = Now.AddHours(30);
        contract.CompleteWork(AutoApproveAfter, secondCompletion);
        contract.ClearDomainEvents();

        contract.AutoApproveWork(Now + AutoApproveAfter).IsError.ShouldBeFalse(); // timer 1

        contract.DomainEvents.ShouldBeEmpty();
        contract.Status.ShouldBe(JobContractStatus.WorkCompleted);

        contract.AutoApproveWork(secondCompletion + AutoApproveAfter); // timer 2
        contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<WorkAutoApproved>();
    }

    [Fact]
    public void Given_work_sent_back_for_revision_When_AutoApproveWork_Then_nothing_happens()
    {
        var contract = Completed();
        contract.RequestRevision(MaxRevisions, Now);
        contract.ClearDomainEvents();

        contract.AutoApproveWork(Now + AutoApproveAfter).IsError.ShouldBeFalse();

        contract.DomainEvents.ShouldBeEmpty();
        contract.Status.ShouldBe(JobContractStatus.WorkStarted);
    }

    // 2.17 Customer RequestRevision -> RevisionRequested, back to WorkStarted
    [Fact]
    public void Given_completed_work_When_RequestRevision_Then_RevisionRequested_and_back_to_WorkStarted()
    {
        var contract = Completed();

        contract.RequestRevision(MaxRevisions, Now).IsError.ShouldBeFalse();

        contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<RevisionRequested>().RevisionCount.ShouldBe(1);
        contract.Status.ShouldBe(JobContractStatus.WorkStarted);
        contract.RevisionCount.ShouldBe(1);
        contract.AutoApproveAtUtc.ShouldBeNull();

        contract.CompleteWork(AutoApproveAfter, Now).IsError.ShouldBeFalse(); // the contractor completes again
        contract.DomainEvents.OfType<WorkCompleted>().Last().RevisionCount.ShouldBe(1);
    }

    // C: rule RevisionCount < MaxRevisions; after the limit only approval is possible.
    [Fact]
    public void Given_MaxRevisions_reached_When_RequestRevision_Then_RevisionLimitReached_and_approve_still_works()
    {
        var contract = Completed();
        for (var i = 0; i < MaxRevisions; i++)
        {
            contract.RequestRevision(MaxRevisions, Now).IsError.ShouldBeFalse();
            contract.CompleteWork(AutoApproveAfter, Now);
        }

        contract.ClearDomainEvents();

        contract.RequestRevision(MaxRevisions, Now).FirstError.ShouldBe(DomainErrors.JobContract.RevisionLimitReached);

        contract.DomainEvents.ShouldBeEmpty();
        contract.RevisionCount.ShouldBe(MaxRevisions);
        contract.Status.ShouldBe(JobContractStatus.WorkCompleted);
        contract.ApproveWork(Now).IsError.ShouldBeFalse();
    }

    [Fact]
    public void Given_work_not_completed_When_RequestRevision_Then_WorkNotCompleted()
    {
        Started().RequestRevision(MaxRevisions, Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotCompleted);
        Approved().RequestRevision(MaxRevisions, Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkNotCompleted);
    }

    // I: a late or repeated MarkContractFunded after work started does nothing and is not an error (D-104).
    [Fact]
    public void Given_work_started_When_MarkFunded_again_Then_nothing_happens_and_no_error()
    {
        foreach (var contract in new[] { Started(), Completed(), Approved() })
        {
            var status = contract.Status;

            contract.MarkFunded(Guid.NewGuid(), contract.Id, escrowIsFunded: true, Price, TimeSpan.FromHours(2), Now).IsError.ShouldBeFalse();

            contract.DomainEvents.ShouldBeEmpty();
            contract.Status.ShouldBe(status);
        }
    }

    [Fact]
    public void Given_work_started_When_CancelHire_Then_nothing_happens()
    {
        var contract = Started();

        contract.CancelHire(escrowFunded: false, Now.AddDays(30)).IsError.ShouldBeFalse();
        contract.CancelHireForUnconfirmedPayment(Now, Now.AddDays(30));

        contract.Status.ShouldBe(JobContractStatus.WorkStarted);
        contract.DomainEvents.ShouldBeEmpty();
    }
}

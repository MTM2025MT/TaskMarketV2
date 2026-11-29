using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Domain.Tests.Execution;

/// <summary>Rows 2.4 to 2.6, the StartWork reminder (D-114) and the JobContract rules of Phase 4b (D-113, D-117).</summary>
public class JobContractCancellationTests
{
    private const decimal Price = 200m;
    private static readonly DateTime Now = new(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Scheduled = Now.AddDays(3);
    private static readonly TimeSpan Grace = TimeSpan.FromHours(2);

    private static JobContract Hired() =>
        JobContract.Hire(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Price, Scheduled, HireSource.DirectOffer,
            Guid.NewGuid(), TimeSpan.FromHours(24), Now).Value;

    private static JobContract Funded(DateTime? fundedAt = null)
    {
        var contract = Hired();
        contract.MarkFunded(Guid.NewGuid(), contract.Id, escrowIsFunded: true, Price, Grace, fundedAt ?? Now).IsError.ShouldBeFalse();
        contract.ClearDomainEvents();
        return contract;
    }

    private static JobContract Started()
    {
        var contract = Funded();
        contract.StartWork(Now).IsError.ShouldBeFalse();
        contract.ClearDomainEvents();
        return contract;
    }

    // ---- 2.4 CancelTask

    [Fact]
    public void Given_funded_When_CancelTask_Then_TaskCancelledByCustomer_with_the_cancel_time()
    {
        var contract = Funded();
        var at = Now.AddHours(5);

        contract.CancelByCustomer(at).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.CancelledByCustomer);
        contract.CancelledAtUtc.ShouldBe(at);
        contract.IsActive.ShouldBeFalse();
        contract.HasEndedWithoutApprovalAt(Now).ShouldBeTrue();
        contract.IsFullRefundDueAt(Now).ShouldBeFalse(); // the customer's choice: the fee rule applies (P13)
        var cancelled = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskCancelledByCustomer>();
        cancelled.CancelledAtUtc.ShouldBe(at);
        cancelled.ScheduledDateUtc.ShouldBe(Scheduled);
        cancelled.Price.ShouldBe(Price);
    }

    // D: cancel is refused once the work started (owner rule 9).
    [Fact]
    public void Given_work_started_When_CancelTask_or_WithdrawFromTask_Then_WorkAlreadyStarted()
    {
        var contract = Started();

        contract.CancelByCustomer(Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkAlreadyStarted);
        contract.WithdrawFromTask(Now).FirstError.ShouldBe(DomainErrors.JobContract.WorkAlreadyStarted);
        contract.Status.ShouldBe(JobContractStatus.WorkStarted);
        contract.DomainEvents.ShouldBeEmpty();
    }

    // D: and once cancelled, the work cannot start.
    [Fact]
    public void Given_cancelled_When_StartWork_Then_NotFunded_and_nothing_changes()
    {
        var contract = Funded();
        contract.CancelByCustomer(Now).IsError.ShouldBeFalse();

        contract.StartWork(Now).FirstError.ShouldBe(DomainErrors.JobContract.NotFunded);
        contract.Status.ShouldBe(JobContractStatus.CancelledByCustomer);
    }

    [Fact]
    public void Given_not_funded_or_already_cancelled_When_CancelTask_Then_CannotCancel()
    {
        Hired().CancelByCustomer(Now).FirstError.ShouldBe(DomainErrors.JobContract.CannotCancel);
        Hired().WithdrawFromTask(Now).FirstError.ShouldBe(DomainErrors.JobContract.CannotCancel);

        var cancelled = Funded();
        cancelled.CancelByCustomer(Now).IsError.ShouldBeFalse();
        cancelled.CancelByCustomer(Now).FirstError.ShouldBe(DomainErrors.JobContract.CannotCancel);
        cancelled.WithdrawFromTask(Now).FirstError.ShouldBe(DomainErrors.JobContract.CannotCancel);
    }

    // ---- 2.5 WithdrawFromTask

    [Fact]
    public void Given_funded_When_WithdrawFromTask_Then_TaskCancelledByContractor_and_a_full_refund_is_due()
    {
        var contract = Funded();

        contract.WithdrawFromTask(Now).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.CancelledByContractor);
        contract.IsFullRefundDueAt(Now).ShouldBeTrue();
        contract.HasEndedWithoutApprovalAt(Now).ShouldBeTrue();
        contract.IsActive.ShouldBeFalse();
        contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskCancelledByContractor>();
    }

    // ---- 2.6 MarkContractorNoShow and the timer (F)

    [Fact]
    public void Given_funded_When_marked_funded_Then_NoShowAtUtc_is_ScheduledDate_plus_grace_and_in_the_event()
    {
        var contract = Hired();
        contract.ClearDomainEvents();
        contract.MarkFunded(Guid.NewGuid(), contract.Id, true, Price, Grace, Now).IsError.ShouldBeFalse();

        contract.NoShowAtUtc.ShouldBe(Scheduled + Grace);
        var funded = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractMarkedFunded>();
        funded.NoShowAtUtc.ShouldBe(Scheduled + Grace);
        funded.ScheduledDateUtc.ShouldBe(Scheduled);
    }

    // F: the money arrived after the scheduled date: the contractor still gets the full grace period.
    [Fact]
    public void Given_funded_after_the_scheduled_date_Then_NoShowAtUtc_counts_from_the_funding()
    {
        var late = Scheduled.AddHours(1);

        Funded(late).NoShowAtUtc.ShouldBe(late + Grace);
    }

    [Fact]
    public void Given_funded_and_grace_over_When_MarkContractorNoShow_Then_ContractorNoShow()
    {
        var contract = Funded();

        contract.MarkContractorNoShow(Scheduled + Grace).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.ContractorNoShow);
        contract.IsFullRefundDueAt(Now).ShouldBeTrue();
        contract.IsActive.ShouldBeFalse();
        contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorNoShow>().ScheduledDateUtc.ShouldBe(Scheduled);
    }

    // F: early timer, work started, contract already ended, or run twice: nothing.
    [Fact]
    public void Given_state_moved_on_When_MarkContractorNoShow_Then_nothing_happens()
    {
        var early = Funded();
        early.MarkContractorNoShow(Scheduled + Grace - TimeSpan.FromSeconds(1)).IsError.ShouldBeFalse();
        early.Status.ShouldBe(JobContractStatus.Funded);

        var started = Started();
        started.MarkContractorNoShow(Scheduled + Grace).IsError.ShouldBeFalse();
        started.Status.ShouldBe(JobContractStatus.WorkStarted);

        var cancelled = Funded();
        cancelled.CancelByCustomer(Now).IsError.ShouldBeFalse();
        cancelled.ClearDomainEvents();
        cancelled.MarkContractorNoShow(Scheduled + Grace).IsError.ShouldBeFalse();
        cancelled.Status.ShouldBe(JobContractStatus.CancelledByCustomer);

        var twice = Funded();
        twice.MarkContractorNoShow(Scheduled + Grace);
        twice.ClearDomainEvents();
        twice.MarkContractorNoShow(Scheduled + Grace + Grace).IsError.ShouldBeFalse();

        foreach (var contract in new[] { early, started, cancelled, twice })
        {
            contract.DomainEvents.ShouldBeEmpty();
        }
    }

    // ---- StartWork reminder (D-114)

    [Fact]
    public void Given_funded_at_the_scheduled_date_When_reminded_Then_StartWorkReminderDue_once()
    {
        var contract = Funded();

        contract.RemindToStartWork(Scheduled).IsError.ShouldBeFalse();
        contract.RemindToStartWork(Scheduled.AddMinutes(5)).IsError.ShouldBeFalse();

        contract.StartWorkReminderSentAtUtc.ShouldBe(Scheduled);
        var reminder = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<StartWorkReminderDue>();
        reminder.NoShowAtUtc.ShouldBe(Scheduled + Grace);
    }

    [Fact]
    public void Given_too_early_or_work_started_When_reminded_Then_no_reminder()
    {
        var early = Funded();
        early.RemindToStartWork(Scheduled.AddSeconds(-1)).IsError.ShouldBeFalse();
        early.StartWorkReminderSentAtUtc.ShouldBeNull();

        var started = Started();
        started.RemindToStartWork(Scheduled).IsError.ShouldBeFalse();
        started.StartWorkReminderSentAtUtc.ShouldBeNull();

        early.DomainEvents.ShouldBeEmpty();
        started.DomainEvents.ShouldBeEmpty();
    }

    // D-104 still holds for ended contracts: a late copy of "funded" changes nothing and is not an error.
    [Fact]
    public void Given_cancelled_after_funding_When_MarkFunded_again_Then_nothing_happens()
    {
        var contract = Funded();
        contract.CancelByCustomer(Now).IsError.ShouldBeFalse();
        contract.ClearDomainEvents();

        contract.MarkFunded(Guid.NewGuid(), contract.Id, true, Price, Grace, Now.AddMinutes(1)).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.CancelledByCustomer);
        contract.DomainEvents.ShouldBeEmpty();
    }
}

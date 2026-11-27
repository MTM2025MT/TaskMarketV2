using TaskMarket.Domain.Common;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Domain.Tests.Marketplace;

/// <summary>MarkTaskCompleted (D-107, owner decision): Assigned -> Completed when the task's own contract is approved.</summary>
public class TaskCompletionTests
{
    private static readonly DateTime Now = new(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);

    private static (TaskItem Task, Guid ContractId) Assigned()
    {
        var task = TaskItemTests.Published();
        var contractId = Guid.NewGuid();
        task.MarkAssigned(contractId, Now.AddDays(5), Now);
        task.ClearDomainEvents();
        return (task, contractId);
    }

    [Fact]
    public void Given_assigned_task_When_its_contract_is_approved_Then_TaskCompleted()
    {
        var (task, contractId) = Assigned();

        task.MarkCompleted(contractId, Now).IsError.ShouldBeFalse();

        var evt = task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskCompleted>();
        evt.JobContractId.ShouldBe(contractId);
        evt.CustomerAccountId.ShouldBe(task.CustomerAccountId);
        task.Status.ShouldBe(TaskItemStatus.Completed);
        task.CompletedAtUtc.ShouldBe(Now);
    }

    // K: sent twice -> no second TaskCompleted.
    [Fact]
    public void Given_completed_task_When_MarkCompleted_again_Then_nothing_happens()
    {
        var (task, contractId) = Assigned();
        task.MarkCompleted(contractId, Now);
        task.ClearDomainEvents();

        task.MarkCompleted(contractId, Now.AddMinutes(1)).IsError.ShouldBeFalse();

        task.DomainEvents.ShouldBeEmpty();
        task.CompletedAtUtc.ShouldBe(Now);
    }

    // K: only the task's own contract can complete it.
    [Fact]
    public void Given_other_contract_or_task_not_assigned_When_MarkCompleted_Then_nothing_happens()
    {
        var (task, _) = Assigned();
        task.MarkCompleted(Guid.NewGuid(), Now).IsError.ShouldBeFalse();
        task.Status.ShouldBe(TaskItemStatus.Assigned);

        var published = TaskItemTests.Published();
        published.MarkCompleted(Guid.NewGuid(), Now).IsError.ShouldBeFalse();
        published.Status.ShouldBe(TaskItemStatus.Published);
        published.DomainEvents.ShouldBeEmpty();
    }

    // K: a Completed task cannot be published, offered, cancelled, hired again or returned to draft.
    [Fact]
    public void Given_completed_task_Then_it_cannot_be_changed_any_more()
    {
        var (task, contractId) = Assigned();
        task.MarkCompleted(contractId, Now);
        task.ClearDomainEvents();

        task.Publish(TimeSpan.FromDays(3), Now).FirstError.ShouldBe(DomainErrors.Task.NotDraft);
        task.ReserveForDirectOffer(Guid.NewGuid(), Now).FirstError.ShouldBe(DomainErrors.Task.NotDraft);
        task.CancelBeforeHire([], Now).FirstError.ShouldBe(DomainErrors.Task.CannotCancel);
        task.MarkAssigned(Guid.NewGuid(), Now.AddDays(1), Now).FirstError.ShouldBe(DomainErrors.Task.NotOpenForHire);
        task.ReturnToDraft(null, null, hasActiveContract: false, Now, contractId).IsError.ShouldBeFalse();

        task.Status.ShouldBe(TaskItemStatus.Completed);
        task.DomainEvents.ShouldBeEmpty();
    }
}

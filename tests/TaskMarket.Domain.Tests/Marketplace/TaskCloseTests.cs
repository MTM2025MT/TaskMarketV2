using TaskMarket.Domain.Common;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Domain.Tests.Marketplace;

/// <summary>Rows 2.11 CloseTask and 2.12 RepostTask (Closed → Draft, owner choice D-116).</summary>
public class TaskCloseTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);

    private static (TaskItem Task, Guid ContractId) Assigned()
    {
        var task = TaskItemTests.Published();
        var contractId = Guid.NewGuid();
        task.MarkAssigned(contractId, Now.AddDays(5), Now);
        task.ClearDomainEvents();
        return (task, contractId);
    }

    [Fact]
    public void Given_assigned_task_When_CloseTask_for_its_contract_Then_TaskClosed()
    {
        var (task, contractId) = Assigned();

        task.Close(contractId, Now).IsError.ShouldBeFalse();

        task.Status.ShouldBe(TaskItemStatus.Closed);
        task.ClosedAtUtc.ShouldBe(Now);
        task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskClosed>().JobContractId.ShouldBe(contractId);
    }

    // G: twice, or for another contract: nothing.
    [Fact]
    public void Given_closed_task_or_another_contract_When_CloseTask_Then_nothing_happens()
    {
        var (task, contractId) = Assigned();
        task.Close(Guid.NewGuid(), Now).IsError.ShouldBeFalse();
        task.Status.ShouldBe(TaskItemStatus.Assigned);

        task.Close(contractId, Now);
        task.ClearDomainEvents();
        task.Close(contractId, Now).IsError.ShouldBeFalse();

        task.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_closed_task_When_RepostTask_Then_draft_again_and_it_can_be_published_with_a_new_date()
    {
        var (task, contractId) = Assigned();
        task.Close(contractId, Now);
        task.ClearDomainEvents();

        task.Repost(Now).IsError.ShouldBeFalse();

        task.Status.ShouldBe(TaskItemStatus.Draft);
        task.JobContractId.ShouldBeNull();
        task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskReposted>();
        task.Publish(TimeSpan.FromDays(3), Now).IsError.ShouldBeFalse();
    }

    [Fact]
    public void Given_task_not_closed_When_RepostTask_Then_NotClosed()
    {
        var (task, _) = Assigned();

        task.Repost(Now).FirstError.ShouldBe(DomainErrors.Task.NotClosed);
        TaskItemTests.Published().Repost(Now).FirstError.ShouldBe(DomainErrors.Task.NotClosed);
    }
}

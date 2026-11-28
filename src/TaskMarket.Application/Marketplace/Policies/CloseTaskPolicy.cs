using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Marketplace.Policies;

/// <summary>
/// P22: when the contractor cancels or does not show up, close the task (the customer may repost it). TaskCancelledByContractor,
/// ContractorNoShow -> CloseTask. Owner choice (D-116, spec conflict): also TaskCancelledByCustomer, a ruling for the customer
/// or a split, and (timer) a rejection that stands at the end of the dispute window. CloseTask re-checks the contract, so a
/// rejection followed by a dispute does not close the task at the window end.
/// </summary>
public sealed class CloseTaskPolicy(ISender sender, IJobScheduler scheduler)
    : IDomainEventHandler<TaskCancelledByContractor>, IDomainEventHandler<ContractorNoShow>, IDomainEventHandler<TaskCancelledByCustomer>,
      IDomainEventHandler<DisputeResolvedForCustomer>, IDomainEventHandler<DisputeResolvedWithSplit>, IDomainEventHandler<WorkRejected>
{
    public Task Handle(TaskCancelledByContractor domainEvent, CancellationToken cancellationToken) =>
        CloseAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    public Task Handle(ContractorNoShow domainEvent, CancellationToken cancellationToken) =>
        CloseAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    public Task Handle(TaskCancelledByCustomer domainEvent, CancellationToken cancellationToken) =>
        CloseAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    public Task Handle(DisputeResolvedForCustomer domainEvent, CancellationToken cancellationToken) =>
        CloseAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    public Task Handle(DisputeResolvedWithSplit domainEvent, CancellationToken cancellationToken) =>
        CloseAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    /// <summary>D-119: the rejection stands at the end of the window unless a dispute was raised.</summary>
    public Task Handle(WorkRejected domainEvent, CancellationToken cancellationToken)
    {
        scheduler.Schedule(new CloseTask(domainEvent.TaskId, domainEvent.JobContractId), domainEvent.DisputeWindowEndsAtUtc);
        return Task.CompletedTask;
    }

    private async Task CloseAsync(Guid taskId, Guid jobContractId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CloseTask(taskId, jobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(CloseTaskPolicy));
    }
}

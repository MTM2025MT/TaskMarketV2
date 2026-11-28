using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Marketplace.Policies;

/// <summary>
/// P22: when the contractor cancels or does not show up, close the task (the customer may repost it). TaskCancelledByContractor,
/// ContractorNoShow -> CloseTask. Owner choice (D-116, spec conflict): also TaskCancelledByCustomer; Phase 4c adds the
/// rejection that stands, the ruling for the customer and the split.
/// </summary>
public sealed class CloseTaskPolicy(ISender sender)
    : IDomainEventHandler<TaskCancelledByContractor>, IDomainEventHandler<ContractorNoShow>, IDomainEventHandler<TaskCancelledByCustomer>
{
    public Task Handle(TaskCancelledByContractor domainEvent, CancellationToken cancellationToken) =>
        CloseAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    public Task Handle(ContractorNoShow domainEvent, CancellationToken cancellationToken) =>
        CloseAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    public Task Handle(TaskCancelledByCustomer domainEvent, CancellationToken cancellationToken) =>
        CloseAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    private async Task CloseAsync(Guid taskId, Guid jobContractId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CloseTask(taskId, jobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(CloseTaskPolicy));
    }
}

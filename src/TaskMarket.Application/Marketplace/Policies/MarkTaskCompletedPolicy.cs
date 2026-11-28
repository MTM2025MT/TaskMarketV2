using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Marketplace.Policies;

/// <summary>
/// When the work is approved or auto-approved, mark the task Completed (D-107, owner decision; not in spec section 8).
/// WorkApproved, WorkAutoApproved -> MarkTaskCompleted.
/// </summary>
public sealed class MarkTaskCompletedPolicy(ISender sender)
    : IDomainEventHandler<WorkApproved>, IDomainEventHandler<WorkAutoApproved>, IDomainEventHandler<DisputeResolvedForContractor>
{
    /// <summary>D-122: the contractor won the dispute, so the task is Completed like after an approval.</summary>
    public Task Handle(DisputeResolvedForContractor domainEvent, CancellationToken cancellationToken) =>
        CompleteAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    public Task Handle(WorkApproved domainEvent, CancellationToken cancellationToken) =>
        CompleteAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    public Task Handle(WorkAutoApproved domainEvent, CancellationToken cancellationToken) =>
        CompleteAsync(domainEvent.TaskId, domainEvent.JobContractId, cancellationToken);

    private async Task CompleteAsync(Guid taskId, Guid jobContractId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new MarkTaskCompleted(taskId, jobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(MarkTaskCompletedPolicy));
    }
}

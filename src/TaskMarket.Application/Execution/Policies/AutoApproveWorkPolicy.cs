using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Execution.Policies;

/// <summary>
/// P16 (timer): if the customer does not respond within AutoApproveAfter of completion, approve automatically.
/// WorkCompleted -> AutoApproveWork at the completion's AutoApproveAtUtc (D-096). The command re-checks the state when it
/// fires, so a timer left from an earlier completion does nothing.
/// </summary>
public sealed class AutoApproveWorkPolicy(IJobScheduler scheduler) : IDomainEventHandler<WorkCompleted>
{
    public Task Handle(WorkCompleted domainEvent, CancellationToken cancellationToken)
    {
        scheduler.Schedule(new AutoApproveWork(domainEvent.JobContractId), domainEvent.AutoApproveAtUtc);
        return Task.CompletedTask;
    }
}

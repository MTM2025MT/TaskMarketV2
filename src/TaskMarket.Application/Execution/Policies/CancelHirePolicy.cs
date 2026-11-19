using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Execution.Policies;

/// <summary>
/// P10 (timer): if escrow is not funded within PaymentWindow after hiring, cancel the hire.
/// ContractorHired -> CancelHire at the contract's payment deadline. The command re-checks the state when it fires.
/// </summary>
public sealed class CancelHirePolicy(IJobScheduler scheduler) : IDomainEventHandler<ContractorHired>
{
    public Task Handle(ContractorHired domainEvent, CancellationToken cancellationToken)
    {
        scheduler.Schedule(new CancelHire(domainEvent.JobContractId), domainEvent.PaymentDueAtUtc);
        return Task.CompletedTask;
    }
}

using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Identity.Commands;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Execution.Policies;

/// <summary>
/// P12 (timer): if work has not started NoShowGracePeriod after the scheduled time, mark a no-show. Listens to
/// ContractMarkedFunded instead of EscrowFunded (D-114, possible spec conflict), so the timer never meets a contract whose
/// Funded copy is not written yet. Schedules MarkContractorNoShow at NoShowAtUtc, and (owner addition) the StartWork reminder
/// at the ScheduledDate; a contract funded after that date gets the reminder at once. Both commands re-check the state.
/// </summary>
public sealed class MarkContractorNoShowPolicy(IJobScheduler scheduler, IClock clock) : IDomainEventHandler<ContractMarkedFunded>
{
    public Task Handle(ContractMarkedFunded domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent.NoShowAtUtc is not { } noShowAt || domainEvent.ScheduledDateUtc is not { } scheduled)
        {
            return Task.CompletedTask; // written before Phase 4b
        }

        var now = clock.UtcNow;
        scheduler.Schedule(new RemindContractorToStartWork(domainEvent.JobContractId), scheduled > now ? scheduled : now);
        scheduler.Schedule(new MarkContractorNoShow(domainEvent.JobContractId), noShowAt);
        return Task.CompletedTask;
    }
}

/// <summary>
/// P14: when the contractor is at fault, refund the customer in full and penalize the contractor. TaskCancelledByContractor,
/// ContractorNoShow, DisputeResolvedForCustomer -> RefundEscrowInFull, PenalizeContractor. Both commands check the contract and
/// act once per contract (items G, O).
/// </summary>
public sealed class RefundAndPenalizeContractorPolicy(ISender sender)
    : IDomainEventHandler<TaskCancelledByContractor>, IDomainEventHandler<ContractorNoShow>,
      IDomainEventHandler<DisputeResolvedForCustomer>
{
    public Task Handle(TaskCancelledByContractor domainEvent, CancellationToken cancellationToken) =>
        RefundAndPenalizeAsync(domainEvent.JobContractId, domainEvent.ContractorProfileId, cancellationToken);

    public Task Handle(ContractorNoShow domainEvent, CancellationToken cancellationToken) =>
        RefundAndPenalizeAsync(domainEvent.JobContractId, domainEvent.ContractorProfileId, cancellationToken);

    public Task Handle(DisputeResolvedForCustomer domainEvent, CancellationToken cancellationToken) =>
        RefundAndPenalizeAsync(domainEvent.JobContractId, domainEvent.ContractorProfileId, cancellationToken);

    private async Task RefundAndPenalizeAsync(Guid jobContractId, Guid contractorProfileId, CancellationToken cancellationToken)
    {
        var refunded = await sender.Send(RefundEscrowInFull.ForEndedContract(jobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(refunded, nameof(RefundAndPenalizeContractorPolicy));
        var penalized = await sender.Send(new PenalizeContractor(contractorProfileId, jobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(penalized, nameof(RefundAndPenalizeContractorPolicy));
    }
}

/// <summary>
/// P13: when the customer cancels, charge the cancellation fee and refund the rest. TaskCancelledByCustomer ->
/// RefundEscrowMinusCancellationFee.
/// </summary>
public sealed class RefundEscrowMinusCancellationFeePolicy(ISender sender) : IDomainEventHandler<TaskCancelledByCustomer>
{
    public async Task Handle(TaskCancelledByCustomer domainEvent, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RefundEscrowMinusCancellationFee(domainEvent.JobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(RefundEscrowMinusCancellationFeePolicy));
    }
}

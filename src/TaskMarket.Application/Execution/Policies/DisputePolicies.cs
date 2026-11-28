using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Application.Execution.Policies;

/// <summary>
/// P17 (timer): if work is rejected and nobody raises a dispute within DisputeWindowAfterRejection, refund the customer in full
/// (no penalty, owner rule 1, D-119). WorkRejected -> RefundEscrowInFull at the window end. The command re-checks under the
/// contract's payment lock and does nothing once the contract is Disputed (item J).
/// </summary>
public sealed class RefundAfterRejectionPolicy(IJobScheduler scheduler) : IDomainEventHandler<WorkRejected>
{
    public Task Handle(WorkRejected domainEvent, CancellationToken cancellationToken)
    {
        scheduler.Schedule(RefundEscrowInFull.ForEndedContract(domainEvent.JobContractId), domainEvent.DisputeWindowEndsAtUtc);
        return Task.CompletedTask;
    }
}

/// <summary>
/// P18: when a dispute is raised, freeze escrow and mark the contract disputed. DisputeRaised -> FreezeEscrow,
/// MarkContractDisputed (the second does nothing: RaiseDispute already marked it, D-121).
/// </summary>
public sealed class FreezeEscrowPolicy(ISender sender) : IDomainEventHandler<DisputeRaised>
{
    public async Task Handle(DisputeRaised domainEvent, CancellationToken cancellationToken)
    {
        var frozen = await sender.Send(new FreezeEscrow(domainEvent.JobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(frozen, nameof(FreezeEscrowPolicy));
        var marked = await sender.Send(new MarkContractDisputed(domainEvent.JobContractId, domainEvent.DisputeTicketId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(marked, nameof(FreezeEscrowPolicy));
    }
}

/// <summary>
/// P21: when a dispute is resolved with a split, refund the customer share and release the contractor share.
/// DisputeResolvedWithSplit -> SplitEscrowFunds (EscrowSplit then triggers P20 for the contractor share).
/// </summary>
public sealed class SplitEscrowFundsPolicy(ISender sender) : IDomainEventHandler<DisputeResolvedWithSplit>
{
    public async Task Handle(DisputeResolvedWithSplit domainEvent, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new SplitEscrowFunds(domainEvent.JobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(SplitEscrowFundsPolicy));
    }
}

/// <summary>
/// D-125 (owner answer; not in spec section 8): when a contractor is suspended, cancel his funded contracts outside the keep
/// window; also when a contract of a suspended contractor is funded later. A contract cancelled for the suspension is refunded
/// in full (no fee, no penalty) and its task goes back to Draft (the customer is emailed that he can publish it again).
/// ContractorSuspended, ContractMarkedFunded -> CancelContractsForSuspension; ContractCancelledForSuspension ->
/// RefundEscrowInFull, ReturnTaskToDraft.
/// </summary>
public sealed class SuspendedContractorPolicy(ISender sender)
    : IDomainEventHandler<ContractorSuspended>, IDomainEventHandler<ContractMarkedFunded>,
      IDomainEventHandler<ContractCancelledForSuspension>
{
    public Task Handle(ContractorSuspended domainEvent, CancellationToken cancellationToken) =>
        SendAsync(new CancelContractsForSuspension(domainEvent.ContractorProfileId), cancellationToken);

    public Task Handle(ContractMarkedFunded domainEvent, CancellationToken cancellationToken) =>
        domainEvent.ContractorProfileId is { } profileId
            ? SendAsync(new CancelContractsForSuspension(profileId), cancellationToken)
            : Task.CompletedTask;

    public async Task Handle(ContractCancelledForSuspension domainEvent, CancellationToken cancellationToken)
    {
        await SendAsync(RefundEscrowInFull.ForEndedContract(domainEvent.JobContractId), cancellationToken);
        await SendAsync(new ReturnTaskToDraft(domainEvent.TaskId, null, null, domainEvent.JobContractId), cancellationToken);
    }

    private async Task SendAsync(ICommand<ErrorOr.ErrorOr<ErrorOr.Success>> command, CancellationToken cancellationToken)
    {
        var result = await sender.Send(command, cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(SuspendedContractorPolicy));
    }
}

/// <summary>Owner rule 7 (D-124): when a contractor is fined, open the fine. ContractorFined -> OpenContractorFine.</summary>
public sealed class OpenContractorFinePolicy(ISender sender) : IDomainEventHandler<ContractorFined>
{
    public async Task Handle(ContractorFined domainEvent, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new OpenContractorFine(domainEvent.ContractorProfileId, domainEvent.JobContractId, domainEvent.Amount), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(OpenContractorFinePolicy));
    }
}

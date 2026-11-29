using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Finance.Policies;

/// <summary>
/// P19: when work is approved or auto-approved, release escrow. WorkApproved, WorkAutoApproved -> ReleaseEscrowFunds.
/// DisputeResolvedForContractor -> ReleaseEscrowFunds too (the ruling may release a Frozen escrow, D-122).
/// </summary>
public sealed class ReleaseEscrowFundsPolicy(ISender sender)
    : IDomainEventHandler<WorkApproved>, IDomainEventHandler<WorkAutoApproved>, IDomainEventHandler<DisputeResolvedForContractor>
{
    public Task Handle(DisputeResolvedForContractor domainEvent, CancellationToken cancellationToken) =>
        ReleaseAsync(domainEvent.JobContractId, cancellationToken);

    public Task Handle(WorkApproved domainEvent, CancellationToken cancellationToken) =>
        ReleaseAsync(domainEvent.JobContractId, cancellationToken);

    public Task Handle(WorkAutoApproved domainEvent, CancellationToken cancellationToken) =>
        ReleaseAsync(domainEvent.JobContractId, cancellationToken);

    private async Task ReleaseAsync(Guid jobContractId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new ReleaseEscrowFunds(jobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(ReleaseEscrowFundsPolicy));
    }
}

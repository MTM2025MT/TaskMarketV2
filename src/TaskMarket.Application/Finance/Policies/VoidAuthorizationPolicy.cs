using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Policies;

/// <summary>
/// When a hire is cancelled, release the customer's authorization hold if one exists (D-083, owner request; not in spec
/// section 8). HireCancelled, EscrowFundingFailed -> VoidAuthorization. EscrowFundingFailed covers a capture confirmed as
/// failed after the hire was already cancelled (D-086); VoidAuthorization does nothing while the hire is active.
/// </summary>
public sealed class VoidAuthorizationPolicy(ISender sender)
    : IDomainEventHandler<HireCancelled>, IDomainEventHandler<EscrowFundingFailed>
{
    public Task Handle(HireCancelled domainEvent, CancellationToken cancellationToken) =>
        VoidAsync(domainEvent.JobContractId, cancellationToken);

    public Task Handle(EscrowFundingFailed domainEvent, CancellationToken cancellationToken) =>
        VoidAsync(domainEvent.JobContractId, cancellationToken);

    private async Task VoidAsync(Guid jobContractId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new VoidAuthorization(jobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(VoidAuthorizationPolicy));
    }
}

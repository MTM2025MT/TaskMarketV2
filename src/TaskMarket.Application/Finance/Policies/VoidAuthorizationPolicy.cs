using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Finance.Policies;

/// <summary>
/// When a hire is cancelled, release the customer's authorization hold if one exists (D-083, owner request; not in spec
/// section 8). HireCancelled -> VoidAuthorization.
/// </summary>
public sealed class VoidAuthorizationPolicy(ISender sender) : IDomainEventHandler<HireCancelled>
{
    public async Task Handle(HireCancelled domainEvent, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new VoidAuthorization(domainEvent.JobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(VoidAuthorizationPolicy));
    }
}

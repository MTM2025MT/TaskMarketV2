using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Identity.Commands;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Application.Identity.Policies;

/// <summary>
/// P2: When contractor identity is verified, make the contractor available for matching.
/// ContractorIdentityVerified -> ActivateContractor.
/// </summary>
public sealed class ActivateContractorPolicy(ISender sender) : IDomainEventHandler<ContractorIdentityVerified>
{
    public async Task Handle(ContractorIdentityVerified domainEvent, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new ActivateContractor(domainEvent.ContractorProfileId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(ActivateContractorPolicy));
    }
}

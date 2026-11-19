using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Execution.Policies;

/// <summary>
/// When escrow is funded, give the contract its own Funded status (D-079, owner request; not in spec section 8).
/// EscrowFunded -> MarkContractFunded. The only way a contract becomes Funded.
/// </summary>
public sealed class MarkContractFundedPolicy(ISender sender) : IDomainEventHandler<EscrowFunded>
{
    public async Task Handle(EscrowFunded domainEvent, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new MarkContractFunded(domainEvent.JobContractId, domainEvent.EscrowPaymentId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(MarkContractFundedPolicy));
    }
}

using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Policies;

/// <summary>
/// P20: when escrow is released, deduct the platform fee and pay the contractor; on failure retry up to PayoutMaxRetries,
/// then flag for Admin. EscrowReleased -> PayoutContractor (attempt 1); ContractorPayoutFailed while retries remain ->
/// PayoutContractor (next attempt, new key). A final failure sends nothing: the payout already needs an Admin (D-099).
/// EscrowPartiallyRefunded (the cancellation fee, D-118) is paid out the same way; EscrowSplit comes in Phase 4c.
/// </summary>
public sealed class PayoutContractorPolicy(ISender sender)
    : IDomainEventHandler<EscrowReleased>, IDomainEventHandler<EscrowPartiallyRefunded>, IDomainEventHandler<ContractorPayoutFailed>
{
    public Task Handle(EscrowReleased domainEvent, CancellationToken cancellationToken) =>
        PayAsync(domainEvent.EscrowPaymentId, 1, cancellationToken);

    /// <summary>D-118: the cancellation fee is the contractor's part and is paid out like a release.</summary>
    public Task Handle(EscrowPartiallyRefunded domainEvent, CancellationToken cancellationToken) =>
        PayAsync(domainEvent.EscrowPaymentId, 1, cancellationToken);

    public Task Handle(ContractorPayoutFailed domainEvent, CancellationToken cancellationToken) =>
        domainEvent.Final
            ? Task.CompletedTask
            : PayAsync(domainEvent.EscrowPaymentId, domainEvent.Attempt + 1, cancellationToken);

    private async Task PayAsync(Guid escrowPaymentId, int attempt, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new PayoutContractor(escrowPaymentId, attempt), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(PayoutContractorPolicy));
    }
}

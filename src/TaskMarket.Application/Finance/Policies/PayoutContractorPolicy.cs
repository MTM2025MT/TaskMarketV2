using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Policies;

/// <summary>
/// P20: when escrow is released, deduct the platform fee and pay the contractor; on failure retry up to PayoutMaxRetries,
/// then flag for Admin. EscrowReleased -> PayoutContractor (attempt 1); ContractorPayoutFailed while retries remain ->
/// PayoutContractor (next attempt, new key). A final failure sends nothing: the payout already needs an Admin (D-099).
/// EscrowPartiallyRefunded (the cancellation fee, D-118) is paid out the same way; EscrowSplit pays the contractor part of a split (D-122).
/// </summary>
public sealed class PayoutContractorPolicy(ISender sender)
    : IDomainEventHandler<EscrowReleased>, IDomainEventHandler<EscrowPartiallyRefunded>, IDomainEventHandler<EscrowSplit>,
      IDomainEventHandler<ContractorPayoutFailed>
{
    /// <summary>P20 on EscrowSplit (D-122): the contractor part of a split ruling; nothing when that part is 0.00.</summary>
    public Task Handle(EscrowSplit domainEvent, CancellationToken cancellationToken) =>
        domainEvent.ContractorPart > 0 ? PayAsync(domainEvent.EscrowPaymentId, 1, cancellationToken) : Task.CompletedTask;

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

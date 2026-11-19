using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Execution.Policies;

/// <summary>
/// When a payment starts waiting for confirmation, or definitely fails, check the hire again (D-086, D-094, owner request;
/// not in spec section 8). EscrowAwaitingConfirmation, EscrowFundingFailed, and PaymentAuthorizationFailed found by the
/// background check (ConfirmedLater) -> CancelHire. CancelHire decides: it waits for the confirmation deadline (which can
/// come before the end of the payment window when the job is soon), cancels a hire whose window has already ended, and
/// otherwise does nothing. A decline the customer sees at once needs no recheck: the window is open then.
/// </summary>
public sealed class RecheckHireAfterPaymentChangePolicy(ISender sender)
    : IDomainEventHandler<EscrowAwaitingConfirmation>,
      IDomainEventHandler<EscrowFundingFailed>,
      IDomainEventHandler<PaymentAuthorizationFailed>
{
    public Task Handle(EscrowAwaitingConfirmation domainEvent, CancellationToken cancellationToken) =>
        RecheckAsync(domainEvent.JobContractId, cancellationToken);

    public Task Handle(EscrowFundingFailed domainEvent, CancellationToken cancellationToken) =>
        RecheckAsync(domainEvent.JobContractId, cancellationToken);

    public Task Handle(PaymentAuthorizationFailed domainEvent, CancellationToken cancellationToken) =>
        domainEvent.ConfirmedLater ? RecheckAsync(domainEvent.JobContractId, cancellationToken) : Task.CompletedTask;

    private async Task RecheckAsync(Guid jobContractId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CancelHire(jobContractId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(RecheckHireAfterPaymentChangePolicy));
    }
}

using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Policies;

/// <summary>P11: When the payment method is authorized, capture the funds into escrow. PaymentMethodAuthorized -> CaptureEscrowFunds.</summary>
public sealed class CaptureEscrowFundsPolicy(ISender sender) : IDomainEventHandler<PaymentMethodAuthorized>
{
    public async Task Handle(PaymentMethodAuthorized domainEvent, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new CaptureEscrowFunds(domainEvent.EscrowPaymentId, domainEvent.JobContractId, domainEvent.AuthorizationAttempt),
            cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(CaptureEscrowFundsPolicy));
    }
}

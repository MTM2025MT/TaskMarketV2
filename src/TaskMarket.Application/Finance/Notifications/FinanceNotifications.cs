using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Notifications;

// Notification handlers (D-046, D-081). They are not policies: they send no commands and change no state.

/// <summary>2.2: the money is in escrow.</summary>
public sealed class NotifyEscrowFundedHandler(INotificationService notifications) : IDomainEventHandler<EscrowFunded>
{
    public Task Handle(EscrowFunded domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyEscrowFundedAsync(domainEvent.JobContractId, cancellationToken);
}

/// <summary>2.2: the capture runs in the background, so the customer learns of a failure here.</summary>
public sealed class NotifyEscrowFundingFailedHandler(INotificationService notifications)
    : IDomainEventHandler<EscrowFundingFailed>
{
    public Task Handle(EscrowFundingFailed domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyEscrowFundingFailedAsync(domainEvent.JobContractId, cancellationToken);
}

/// <summary>2.3: both sides learn that the hire was cancelled.</summary>
public sealed class NotifyHireCancelledHandler(INotificationService notifications) : IDomainEventHandler<HireCancelled>
{
    public Task Handle(HireCancelled domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyHireCancelledAsync(
            domainEvent.TaskId, domainEvent.CustomerAccountId, domainEvent.ContractorAccountId, cancellationToken);
}

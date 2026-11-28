using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Execution.Notifications;

// Phase 4b notification handlers (D-126). They send no commands and change no state. Delivery is at-least-once (D-046).

/// <summary>2.4, 2.5, 2.6: both sides learn that the contract ended.</summary>
public sealed class NotifyContractEndedHandler(INotificationService notifications)
    : IDomainEventHandler<TaskCancelledByCustomer>, IDomainEventHandler<TaskCancelledByContractor>, IDomainEventHandler<ContractorNoShow>
{
    public Task Handle(TaskCancelledByCustomer domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractNoticeAsync(domainEvent.JobContractId, ContractNotice.CancelledByCustomer, cancellationToken);

    public Task Handle(TaskCancelledByContractor domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractNoticeAsync(domainEvent.JobContractId, ContractNotice.CancelledByContractor, cancellationToken);

    public Task Handle(ContractorNoShow domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractNoticeAsync(domainEvent.JobContractId, ContractNotice.ContractorNoShow, cancellationToken);
}

/// <summary>D-114: the contractor is reminded to press StartWork.</summary>
public sealed class NotifyStartWorkReminderHandler(INotificationService notifications) : IDomainEventHandler<StartWorkReminderDue>
{
    public Task Handle(StartWorkReminderDue domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyStartWorkReminderAsync(domainEvent.JobContractId, domainEvent.NoShowAtUtc, cancellationToken);
}

/// <summary>2.7: the customer learns what was refunded and the fee.</summary>
public sealed class NotifyEscrowPartiallyRefundedHandler(INotificationService notifications)
    : IDomainEventHandler<EscrowPartiallyRefunded>
{
    public Task Handle(EscrowPartiallyRefunded domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyEscrowPartiallyRefundedAsync(
            domainEvent.JobContractId, domainEvent.RefundedAmount, domainEvent.ContractorShare, cancellationToken);
}

/// <summary>2.10: the customer learns about the discount credit.</summary>
public sealed class NotifyDiscountCreditIssuedHandler(INotificationService notifications) : IDomainEventHandler<DiscountCreditIssued>
{
    public Task Handle(DiscountCreditIssued domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyDiscountCreditIssuedAsync(
            domainEvent.CustomerAccountId, domainEvent.Amount, domainEvent.Balance, cancellationToken);
}

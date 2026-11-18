using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Application.Marketplace.Notifications;

// Notification handlers (D-046). They are not policies: they send no commands and change no state.

/// <summary>1.11: notify the matched contractors.</summary>
public sealed class NotifyMatchedContractorsHandler(INotificationService notifications)
    : IDomainEventHandler<TaskMatchedWithContractors>
{
    public Task Handle(TaskMatchedWithContractors domainEvent, CancellationToken cancellationToken) =>
        domainEvent.ContractorProfileIds.Count == 0
            ? Task.CompletedTask
            : notifications.NotifyTaskMatchedAsync(domainEvent.TaskId, domainEvent.ContractorProfileIds, cancellationToken);
}

/// <summary>Tell the contractor about a direct offer.</summary>
public sealed class NotifyDirectOfferReceivedHandler(INotificationService notifications)
    : IDomainEventHandler<DirectOfferSent>
{
    public Task Handle(DirectOfferSent domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyDirectOfferReceivedAsync(
            domainEvent.DirectOfferId, domainEvent.TaskId, domainEvent.ContractorAccountId, cancellationToken);
}

/// <summary>D-062: tell the contractors whose open offer or bid ended with the cancelled task.</summary>
public sealed class NotifyTaskCancelledHandler(INotificationService notifications)
    : IDomainEventHandler<TaskCancelledBeforeHire>
{
    public Task Handle(TaskCancelledBeforeHire domainEvent, CancellationToken cancellationToken) =>
        domainEvent.AffectedContractorAccountIds.Count == 0
            ? Task.CompletedTask
            : notifications.NotifyTaskCancelledAsync(
                domainEvent.TaskId, domainEvent.AffectedContractorAccountIds, cancellationToken);
}

/// <summary>Tell both sides about the hire.</summary>
public sealed class NotifyContractorHiredHandler(INotificationService notifications)
    : IDomainEventHandler<ContractorHired>
{
    public Task Handle(ContractorHired domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractorHiredAsync(domainEvent.JobContractId, domainEvent.TaskId,
            domainEvent.CustomerAccountId, domainEvent.ContractorAccountId, cancellationToken);
}

using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Application.Execution.Notifications;

// Phase 4c notification handlers (D-126). They send no commands and change no state. Delivery is at-least-once (D-046).

/// <summary>2.18, 2.22, D-125: the parties learn about the rejection, the ruling, or the cancellation for a suspension.</summary>
public sealed class NotifyDisputeOutcomeHandler(INotificationService notifications)
    : IDomainEventHandler<WorkRejected>, IDomainEventHandler<DisputeResolvedForContractor>,
      IDomainEventHandler<DisputeResolvedForCustomer>, IDomainEventHandler<DisputeResolvedWithSplit>,
      IDomainEventHandler<ContractCancelledForSuspension>
{
    public Task Handle(WorkRejected domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractNoticeAsync(domainEvent.JobContractId, ContractNotice.WorkRejected, cancellationToken);

    public Task Handle(DisputeResolvedForContractor domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractNoticeAsync(domainEvent.JobContractId, ContractNotice.DisputeResolvedForContractor, cancellationToken);

    public Task Handle(DisputeResolvedForCustomer domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractNoticeAsync(domainEvent.JobContractId, ContractNotice.DisputeResolvedForCustomer, cancellationToken);

    public Task Handle(DisputeResolvedWithSplit domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractNoticeAsync(domainEvent.JobContractId, ContractNotice.DisputeResolvedWithSplit, cancellationToken);

    public Task Handle(ContractCancelledForSuspension domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractNoticeAsync(domainEvent.JobContractId, ContractNotice.CancelledForSuspension, cancellationToken);
}

/// <summary>2.19: the other side and every Admin learn that a dispute was raised.</summary>
public sealed class NotifyDisputeRaisedHandler(INotificationService notifications) : IDomainEventHandler<DisputeRaised>
{
    public Task Handle(DisputeRaised domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyDisputeRaisedAsync(domainEvent.DisputeTicketId, domainEvent.JobContractId,
            domainEvent.RaisedBy == DisputeSide.Customer, cancellationToken);
}

/// <summary>2.9 and D-125: the contractor learns about each penalty and about a lifted suspension.</summary>
public sealed class NotifyContractorPenaltyHandler(INotificationService notifications)
    : IDomainEventHandler<ContractorWarned>, IDomainEventHandler<ContractorFined>, IDomainEventHandler<ContractorSuspended>,
      IDomainEventHandler<ContractorSuspensionLifted>
{
    public Task Handle(ContractorWarned domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractorPenalizedAsync(domainEvent.UserAccountId, nameof(PenaltyLevel.Warning), domainEvent.PenaltyCount,
            0m, cancellationToken);

    public Task Handle(ContractorFined domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractorPenalizedAsync(domainEvent.UserAccountId, nameof(PenaltyLevel.Fine), domainEvent.PenaltyCount,
            domainEvent.Amount, cancellationToken);

    public Task Handle(ContractorSuspended domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractorPenalizedAsync(domainEvent.UserAccountId, nameof(PenaltyLevel.Suspension),
            domainEvent.PenaltyCount, 0m, cancellationToken);

    public Task Handle(ContractorSuspensionLifted domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractorSuspensionLiftedAsync(domainEvent.UserAccountId, cancellationToken);
}

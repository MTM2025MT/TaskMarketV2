using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Execution.Notifications;

// Notification handlers (D-046, D-106). They are not policies: they send no commands and change no state.

/// <summary>2.13: the customer learns that the work started.</summary>
public sealed class NotifyWorkStartedHandler(INotificationService notifications) : IDomainEventHandler<WorkStarted>
{
    public Task Handle(WorkStarted domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyWorkStartedAsync(domainEvent.JobContractId, cancellationToken);
}

/// <summary>2.14: the customer is asked to approve or request a revision before the work is approved automatically.</summary>
public sealed class NotifyWorkCompletedHandler(INotificationService notifications) : IDomainEventHandler<WorkCompleted>
{
    public Task Handle(WorkCompleted domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyWorkCompletedAsync(domainEvent.JobContractId, domainEvent.AutoApproveAtUtc, cancellationToken);
}

/// <summary>2.17: the contractor must complete the work again.</summary>
public sealed class NotifyRevisionRequestedHandler(INotificationService notifications)
    : IDomainEventHandler<RevisionRequested>
{
    public Task Handle(RevisionRequested domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyRevisionRequestedAsync(domainEvent.JobContractId, domainEvent.RevisionCount, cancellationToken);
}

/// <summary>2.15 / 2.16: the contractor learns that the work was approved.</summary>
public sealed class NotifyWorkApprovedHandler(INotificationService notifications)
    : IDomainEventHandler<WorkApproved>, IDomainEventHandler<WorkAutoApproved>
{
    public Task Handle(WorkApproved domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyWorkApprovedAsync(domainEvent.JobContractId, automatically: false, cancellationToken);

    public Task Handle(WorkAutoApproved domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyWorkApprovedAsync(domainEvent.JobContractId, automatically: true, cancellationToken);
}

/// <summary>2.25: the contractor learns that the money was sent (net amount and fee).</summary>
public sealed class NotifyContractorPaidOutHandler(INotificationService notifications)
    : IDomainEventHandler<ContractorPaidOut>
{
    public Task Handle(ContractorPaidOut domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyContractorPaidOutAsync(domainEvent.PayoutId, cancellationToken);
}

/// <summary>D-099: the payout failed after every retry, so a person must pay the contractor.</summary>
public sealed class AlertAdminsOfFailedPayoutHandler(INotificationService notifications)
    : IDomainEventHandler<ContractorPayoutFailed>
{
    public Task Handle(ContractorPayoutFailed domainEvent, CancellationToken cancellationToken) =>
        domainEvent.Final
            ? notifications.NotifyAdminsOfPaymentProblemsAsync(
                [new PaymentProblem(PaymentProblemKind.PayoutFailed, domainEvent.JobContractId, domainEvent.EscrowPaymentId,
                    domainEvent.OutcomeUnknown
                        ? $"The contractor payout (attempt {domainEvent.Attempt}) never got an answer. Ask the payment provider "
                          + "whether it was paid before paying again."
                        : $"The contractor payout was refused on every attempt ({domainEvent.FailureCode}). Pay the contractor "
                          + "with the payment provider.")],
                cancellationToken)
            : Task.CompletedTask;
}

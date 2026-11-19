using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Notifications;

// Notification handlers (D-046, D-081, D-088). They are not policies: they send no commands and change no state.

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
        notifications.NotifyEscrowFundingFailedAsync(domainEvent.JobContractId, domainEvent.OutcomeUnknown, cancellationToken);
}

/// <summary>D-073: a capture that never got an answer may have taken the money, so an Admin must check it.</summary>
public sealed class AlertAdminsOfUnknownCaptureHandler(INotificationService notifications)
    : IDomainEventHandler<EscrowFundingFailed>
{
    public Task Handle(EscrowFundingFailed domainEvent, CancellationToken cancellationToken) =>
        domainEvent.OutcomeUnknown
            ? notifications.NotifyAdminsOfPaymentProblemsAsync(
                [new PaymentProblem(PaymentProblemKind.CaptureOutcomeUnknown, domainEvent.JobContractId, domainEvent.EscrowPaymentId,
                    $"The capture for authorization attempt {domainEvent.AuthorizationAttempt} gave no result after every retry. "
                    + "Check with the payment provider whether the money was taken.")],
                cancellationToken)
            : Task.CompletedTask;
}

/// <summary>D-083: an authorization hold of a cancelled hire could not be released.</summary>
public sealed class AlertAdminsOfFailedVoidHandler(INotificationService notifications)
    : IDomainEventHandler<AuthorizationVoidFailed>
{
    public Task Handle(AuthorizationVoidFailed domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyAdminsOfPaymentProblemsAsync(
            [new PaymentProblem(PaymentProblemKind.VoidFailed, domainEvent.JobContractId, domainEvent.EscrowPaymentId,
                $"The authorization hold of the cancelled hire was not released ({domainEvent.FailureCode}). "
                + "Release it with the payment provider.")],
            cancellationToken);
}

/// <summary>2.3: both sides learn that the hire was cancelled.</summary>
public sealed class NotifyHireCancelledHandler(INotificationService notifications) : IDomainEventHandler<HireCancelled>
{
    public Task Handle(HireCancelled domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyHireCancelledAsync(
            domainEvent.TaskId, domainEvent.CustomerAccountId, domainEvent.ContractorAccountId, cancellationToken);
}

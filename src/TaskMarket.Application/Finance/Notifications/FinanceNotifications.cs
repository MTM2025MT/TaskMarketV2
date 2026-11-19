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
        notifications.NotifyEscrowFundingFailedAsync(domainEvent.JobContractId, cancellationToken);
}

/// <summary>
/// D-094: an authorization that never answered was resolved in the background, so the customer, who saw a 503, is told
/// to pay again (nothing is sent once the hire is cancelled or the window is over). A decline seen at once needs no email.
/// </summary>
public sealed class NotifyAuthorizationResolvedLaterHandler(INotificationService notifications)
    : IDomainEventHandler<PaymentAuthorizationFailed>
{
    public Task Handle(PaymentAuthorizationFailed domainEvent, CancellationToken cancellationToken) =>
        domainEvent.ConfirmedLater
            ? notifications.NotifyEscrowFundingFailedAsync(domainEvent.JobContractId, cancellationToken)
            : Task.CompletedTask;
}

/// <summary>D-086, D-094: the gateway never confirmed a capture or authorization within PaymentConfirmationMaxDuration.</summary>
public sealed class AlertAdminsOfUnconfirmedCaptureHandler(INotificationService notifications)
    : IDomainEventHandler<EscrowConfirmationTimedOut>
{
    public Task Handle(EscrowConfirmationTimedOut domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyAdminsOfPaymentProblemsAsync(
            [new PaymentProblem(PaymentProblemKind.CaptureUnconfirmed, domainEvent.JobContractId, domainEvent.EscrowPaymentId,
                $"The payment of authorization attempt {domainEvent.AuthorizationAttempt} (authorization or capture) is still "
                + "unknown after every check. Ask the payment provider whether money was held or taken; release or refund it "
                + "if the hire is cancelled.")],
            cancellationToken);
}

/// <summary>D-083: an authorization hold could not be released.</summary>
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

/// <summary>D-091: the customer gets the money back.</summary>
public sealed class NotifyEscrowRefundedHandler(INotificationService notifications) : IDomainEventHandler<EscrowRefunded>
{
    public Task Handle(EscrowRefunded domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyEscrowRefundedAsync(domainEvent.JobContractId, cancellationToken);
}

/// <summary>D-091: the automatic refund failed, so a person must return the money.</summary>
public sealed class AlertAdminsOfFailedRefundHandler(INotificationService notifications)
    : IDomainEventHandler<EscrowRefundFailed>
{
    public Task Handle(EscrowRefundFailed domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyAdminsOfPaymentProblemsAsync(
            [new PaymentProblem(PaymentProblemKind.RefundFailed, domainEvent.JobContractId, domainEvent.EscrowPaymentId,
                $"The payment of {domainEvent.Amount} was taken for a cancelled hire but the refund failed ({domainEvent.FailureCode}). "
                + "Refund the customer with the payment provider.")],
            cancellationToken);
}

/// <summary>2.3: both sides learn that the hire was cancelled, and why (D-086).</summary>
public sealed class NotifyHireCancelledHandler(INotificationService notifications) : IDomainEventHandler<HireCancelled>
{
    public Task Handle(HireCancelled domainEvent, CancellationToken cancellationToken) =>
        notifications.NotifyHireCancelledAsync(
            domainEvent.TaskId, domainEvent.CustomerAccountId, domainEvent.ContractorAccountId, domainEvent.PaymentUnconfirmed,
            cancellationToken);
}

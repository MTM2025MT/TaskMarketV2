using ErrorOr;
using Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Commands;

/// <summary>
/// System ConfirmEscrowAuthorization (sent by the hourly payment-confirmation job, D-094; owner request, not in spec
/// section 7). Like ConfirmEscrowCapture (D-086), but for an authorization that never answered. It asks the gateway about
/// the authorization's own key, also after the hire was cancelled, until PaymentConfirmationMaxDuration:
/// <list type="bullet">
/// <item>Succeeded: the hold is not used. The attempt fails (PaymentAuthorizationFailed, ConfirmedLater) and its hold is
/// voided at once; if that void gets no answer, the next attempt or the cancellation voids it with the same key (D-083).</item>
/// <item>Failed: the attempt fails (PaymentAuthorizationFailed, ConfirmedLater) and the customer may pay again.</item>
/// <item>Unknown past the limit: NeedsAdmin and EscrowConfirmationTimedOut (Admin alert).</item>
/// </list>
/// An authorization left in flight (for example after a crash) is first marked as waiting for confirmation.
/// </summary>
public sealed record ConfirmEscrowAuthorization(Guid EscrowPaymentId) : ICommand<ErrorOr<Success>>;

public sealed class ConfirmEscrowAuthorizationHandler(
    IEscrowPaymentRepository payments,
    IPaymentGateway gateway,
    IPaymentAuditLog audit,
    INotificationService notifications,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options,
    ILogger<ConfirmEscrowAuthorizationHandler> logger) : ICommandHandler<ConfirmEscrowAuthorization, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(ConfirmEscrowAuthorization command, CancellationToken cancellationToken)
    {
        var payment = await payments.GetByIdAsync(command.EscrowPaymentId, cancellationToken);
        if (payment is null)
        {
            return DomainErrors.EscrowPayment.NotFound;
        }

        if (payment.Status != EscrowPaymentStatus.Authorizing || payment.NeedsAdmin)
        {
            return Result.Success; // settled, or handed to the Admins
        }

        var status = await PaymentGatewayCaller.GetStatusAsync(gateway,
            PaymentAuditTarget.ForEscrow(payment.Id, PaymentOperation.Authorize, payment.AuthorizationIdempotencyKey()), audit, clock, logger,
            cancellationToken);

        await using (var transaction = await unitOfWork.BeginExclusiveTransactionAsync(
            PaymentLocks.ForContract(payment.JobContractId), cancellationToken))
        {
            var now = clock.UtcNow;
            payment.RecordAuthorizationOutcomeUnknown(payment.AuthorizationAttempt, now); // an attempt left in flight
            switch (status.Status)
            {
                case PaymentOperationStatus.Succeeded:
                    payment.RecordAuthorizationConfirmedSucceeded(status.Reference!, confirmedLater: true, now);
                    break;

                case PaymentOperationStatus.Failed:
                    payment.RecordAuthorizationConfirmedFailed(status.FailureCode ?? "authorization_failed", confirmedLater: true, now);
                    break;

                default:
                    if (payment.RecordConfirmationStillUnknown(options.Value.PaymentConfirmationMaxDuration, now))
                    {
                        logger.LogError(
                            "Authorization of escrow payment {EscrowPaymentId} is still unknown after {MaxDuration}; Admins alerted",
                            payment.Id, options.Value.PaymentConfirmationMaxDuration);
                    }

                    break;
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (payment.HasHoldToVoidBeforeNewAttempt)
        {
            await VoidHoldAsync(payment, cancellationToken);
        }

        return Result.Success;
    }

    private async Task VoidHoldAsync(EscrowPayment payment, CancellationToken cancellationToken)
    {
        var request = new VoidAuthorizationRequest(payment.VoidIdempotencyKey(), payment.GatewayAuthorizationReference!);
        var result = await PaymentGatewayCaller.CallAsync(
            () => gateway.VoidAuthorizationAsync(request, cancellationToken),
            PaymentAuditTarget.ForEscrow(payment.Id, PaymentOperation.Void, request.IdempotencyKey), audit, clock, logger,
            cancellationToken);

        switch (result.Outcome)
        {
            case PaymentGatewayOutcome.Succeeded:
                payment.RecordPreviousAuthorizationVoided(result.Reference!, clock.UtcNow);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                break;

            case PaymentGatewayOutcome.Declined:
                logger.LogError("Hold of escrow payment {EscrowPaymentId} confirmed late could not be voided: {Code}",
                    payment.Id, result.FailureCode);
                await notifications.NotifyAdminsOfPaymentProblemsAsync(
                    [new PaymentProblem(PaymentProblemKind.VoidFailed, payment.JobContractId, payment.Id,
                        $"An authorization that never answered was granted after all, and its hold was not released "
                        + $"({result.FailureCode}). Release it with the payment provider.")],
                    cancellationToken);
                break;

            default:
                break; // the next attempt (D-083) or the cancellation (VoidAuthorization) voids it with the same key
        }
    }
}

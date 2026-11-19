using ErrorOr;
using Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Commands;

/// <summary>
/// System ConfirmEscrowCapture (sent by the hourly payment-confirmation job, D-086/D-093; owner request, not in spec
/// section 7). Asks the gateway what happened to a capture that never answered, with the capture's own idempotency key,
/// and keeps asking until PaymentConfirmationMaxDuration, also after the hire was cancelled:
/// <list type="bullet">
/// <item>Succeeded, hire still active: EscrowFunded (MarkContractFunded and the rest follow as usual).</item>
/// <item>Succeeded, hire cancelled: Refunding, then RefundEscrowInFull returns the money (D-091).</item>
/// <item>Failed: EscrowFundingFailed; the customer may pay again while the hire is active.</item>
/// <item>Unknown past the limit: NeedsAdmin and EscrowConfirmationTimedOut (Admin alert).</item>
/// </list>
/// The gateway is asked without a lock; the result is applied under the contract's payment lock (D-074), with a fresh
/// read of the contract, so it cannot interleave with CancelHire.
/// </summary>
public sealed record ConfirmEscrowCapture(Guid EscrowPaymentId) : ICommand<ErrorOr<Success>>;

public sealed class ConfirmEscrowCaptureHandler(
    IEscrowPaymentRepository payments,
    IJobContractRepository contracts,
    IPaymentGateway gateway,
    IJobScheduler scheduler,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options,
    ILogger<ConfirmEscrowCaptureHandler> logger) : ICommandHandler<ConfirmEscrowCapture, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(ConfirmEscrowCapture command, CancellationToken cancellationToken)
    {
        var payment = await payments.GetByIdAsync(command.EscrowPaymentId, cancellationToken);
        if (payment is null)
        {
            return DomainErrors.EscrowPayment.NotFound;
        }

        if (payment.Status != EscrowPaymentStatus.AwaitingConfirmation || payment.NeedsAdmin)
        {
            return Result.Success; // settled, or handed to the Admins
        }

        var status = await AskGatewayAsync(payment, cancellationToken);
        var needsRefund = false;

        await using (var transaction = await unitOfWork.BeginExclusiveTransactionAsync(
            PaymentLocks.ForContract(payment.JobContractId), cancellationToken))
        {
            var now = clock.UtcNow;
            switch (status.Status)
            {
                case PaymentOperationStatus.Succeeded:
                    var contract = await contracts.GetByIdAsync(payment.JobContractId, cancellationToken);
                    if (contract is null)
                    {
                        return DomainErrors.JobContract.NotFound;
                    }

                    var hireStillActive = contract.Status == JobContractStatus.AwaitingPayment;
                    needsRefund = payment.RecordCaptureConfirmed(status.Reference!, hireStillActive, now);
                    break;

                case PaymentOperationStatus.Failed:
                    payment.RecordCaptureConfirmedFailed(status.FailureCode ?? "capture_failed", now);
                    break;

                default:
                    if (payment.RecordConfirmationStillUnknown(options.Value.PaymentConfirmationMaxDuration, now))
                    {
                        logger.LogError(
                            "Capture of escrow payment {EscrowPaymentId} is still unknown after {MaxDuration}; Admins alerted",
                            payment.Id, options.Value.PaymentConfirmationMaxDuration);
                    }

                    break;
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (needsRefund)
        {
            scheduler.Schedule(new RefundEscrowInFull(payment.Id), clock.UtcNow);
        }

        return Result.Success;
    }

    private async Task<PaymentOperationStatusResult> AskGatewayAsync(EscrowPayment payment, CancellationToken cancellationToken)
    {
        try
        {
            return await gateway.GetOperationStatusAsync(payment.CaptureIdempotencyKey(), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Payment gateway status check failed for escrow payment {EscrowPaymentId}", payment.Id);
            return PaymentOperationStatusResult.Unknown;
        }
    }
}

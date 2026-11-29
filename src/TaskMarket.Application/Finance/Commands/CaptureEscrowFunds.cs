using ErrorOr;
using Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Finance.Commands;

/// <summary>
/// 2.2 System CaptureEscrowFunds (calls the gateway; sent by P11) -> EscrowFunded / EscrowFundingFailed.
/// Carries the authorization attempt it belongs to and does nothing once the state has moved on (D-041).
/// A new capture starts only while the hire is waiting for payment and the window is open, under the contract's
/// payment lock (D-074). An unknown gateway outcome is repeated by sending this same command again after
/// PaymentRetryDelay, so every retry uses the same idempotency key; after PaymentMaxRetries the capture waits for
/// confirmation and ConfirmEscrowCapture asks the gateway for its result (D-073, D-086).
/// </summary>
public sealed record CaptureEscrowFunds(Guid EscrowPaymentId, Guid JobContractId, int AuthorizationAttempt)
    : ICommand<ErrorOr<Success>>;

public sealed class CaptureEscrowFundsHandler(
    IEscrowPaymentRepository payments,
    IJobContractRepository contracts,
    IPaymentGateway gateway,
    IPaymentAuditLog audit,
    IJobScheduler scheduler,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options,
    ILogger<CaptureEscrowFundsHandler> logger) : ICommandHandler<CaptureEscrowFunds, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(CaptureEscrowFunds command, CancellationToken cancellationToken)
    {
        EscrowPayment? payment;
        await using (var transaction = await unitOfWork.BeginExclusiveTransactionAsync(
            PaymentLocks.ForContract(command.JobContractId), cancellationToken))
        {
            payment = await payments.GetByIdAsync(command.EscrowPaymentId, cancellationToken);
            if (payment is null)
            {
                return DomainErrors.EscrowPayment.NotFound;
            }

            if (payment.AuthorizationAttempt != command.AuthorizationAttempt)
            {
                return Result.Success; // the customer has started a newer attempt
            }

            if (payment.Status == EscrowPaymentStatus.Authorized)
            {
                var contract = await contracts.GetByIdAsync(payment.JobContractId, cancellationToken);
                if (contract is null)
                {
                    return DomainErrors.JobContract.NotFound;
                }

                var now = clock.UtcNow;
                if (contract.EnsureAwaitingPayment(now).IsError)
                {
                    return Result.Success; // hire cancelled or window over: no money may move
                }

                var begun = payment.BeginCapture(command.AuthorizationAttempt, now);
                if (begun.IsError)
                {
                    return begun.Errors;
                }

                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            else if (payment.Status != EscrowPaymentStatus.Capturing)
            {
                return Result.Success; // already settled
            }

            await transaction.CommitAsync(cancellationToken);
        }

        var request = new CapturePaymentRequest(
            payment.CaptureIdempotencyKey(), payment.Amount, payment.GatewayAuthorizationReference!);
        var result = await PaymentGatewayCaller.CallAsync(
            () => gateway.CaptureAsync(request, cancellationToken),
            PaymentAuditTarget.ForEscrow(payment.Id, PaymentOperation.Capture, request.IdempotencyKey), audit, clock, logger,
            cancellationToken);

        switch (result.Outcome)
        {
            case PaymentGatewayOutcome.Succeeded:
                payment.RecordCaptureSucceeded(command.AuthorizationAttempt, result.Reference!, clock.UtcNow);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                break;

            case PaymentGatewayOutcome.Declined:
                payment.RecordCaptureDeclined(command.AuthorizationAttempt, result.FailureCode!, clock.UtcNow);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                break;

            default:
                var now = clock.UtcNow;
                var decision = payment.RecordCaptureOutcomeUnknown(command.AuthorizationAttempt, options.Value.PaymentMaxRetries, now);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                if (decision == GatewayRetryDecision.Retry)
                {
                    scheduler.Schedule(command, now + options.Value.PaymentRetryDelay);
                }
                else if (decision == GatewayRetryDecision.GaveUp)
                {
                    logger.LogWarning(
                        "Capture for escrow payment {EscrowPaymentId} gave no result after {MaxRetries} retries; waiting for confirmation",
                        payment.Id, options.Value.PaymentMaxRetries);
                }

                break;
        }

        return Result.Success;
    }
}

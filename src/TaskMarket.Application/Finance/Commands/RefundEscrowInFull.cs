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
/// 2.8 System RefundEscrowInFull (calls the gateway) -> EscrowRefunded. Built early for one case only (D-091): a capture
/// confirmed after its hire was cancelled. It acts only on an escrow in Refunding and does nothing once the refund is
/// settled. Unknown outcomes are retried with the same key up to PaymentMaxRetries, then EscrowRefundFailed alerts the
/// Admins (D-073). Phase 4 adds the P14/P17 triggers for funded escrows.
/// </summary>
public sealed record RefundEscrowInFull(Guid EscrowPaymentId) : ICommand<ErrorOr<Success>>;

public sealed class RefundEscrowInFullHandler(
    IEscrowPaymentRepository payments,
    IPaymentGateway gateway,
    IPaymentAuditLog audit,
    IJobScheduler scheduler,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options,
    ILogger<RefundEscrowInFullHandler> logger) : ICommandHandler<RefundEscrowInFull, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(RefundEscrowInFull command, CancellationToken cancellationToken)
    {
        var payment = await payments.GetByIdAsync(command.EscrowPaymentId, cancellationToken);
        if (payment is null)
        {
            return DomainErrors.EscrowPayment.NotFound;
        }

        if (payment.Status != EscrowPaymentStatus.Refunding)
        {
            return Result.Success;
        }

        var request = new RefundPaymentRequest(payment.RefundIdempotencyKey(), payment.Amount, payment.GatewayCaptureReference!);
        var result = await PaymentGatewayCaller.CallAsync(
            () => gateway.RefundAsync(request, cancellationToken),
            PaymentAuditTarget.ForEscrow(payment.Id, PaymentOperation.Refund, request.IdempotencyKey), audit, clock, logger,
            cancellationToken);

        var now = clock.UtcNow;
        switch (result.Outcome)
        {
            case PaymentGatewayOutcome.Succeeded:
                payment.RecordRefundSucceeded(result.Reference!, now);
                break;

            case PaymentGatewayOutcome.Declined:
                payment.RecordRefundDeclined(result.FailureCode!, now);
                break;

            default:
                if (payment.RecordRefundOutcomeUnknown(options.Value.PaymentMaxRetries, now) == GatewayRetryDecision.Retry)
                {
                    await unitOfWork.SaveChangesAsync(cancellationToken);
                    scheduler.Schedule(command, now + options.Value.PaymentRetryDelay);
                    return Result.Success;
                }

                break;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

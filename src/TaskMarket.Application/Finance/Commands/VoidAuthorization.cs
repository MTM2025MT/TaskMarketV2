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
/// System VoidAuthorization (calls the gateway; sent by <c>VoidAuthorizationPolicy</c> on HireCancelled) ->
/// AuthorizationVoided / AuthorizationVoidFailed (D-083, owner request; not in spec section 7). Releases the hold of an
/// authorization that will never be captured. Acts only when the hire is cancelled, and does nothing once the state has
/// moved on. Unknown outcomes are retried like a capture: same command, same key, at most PaymentMaxRetries (D-073).
/// </summary>
public sealed record VoidAuthorization(Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class VoidAuthorizationHandler(
    IJobContractRepository contracts,
    IEscrowPaymentRepository payments,
    IPaymentGateway gateway,
    IPaymentAuditLog audit,
    IJobScheduler scheduler,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options,
    ILogger<VoidAuthorizationHandler> logger) : ICommandHandler<VoidAuthorization, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(VoidAuthorization command, CancellationToken cancellationToken)
    {
        EscrowPayment? payment;
        await using (var transaction = await unitOfWork.BeginExclusiveTransactionAsync(
            PaymentLocks.ForContract(command.JobContractId), cancellationToken))
        {
            var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
            if (contract is null)
            {
                return DomainErrors.JobContract.NotFound;
            }

            if (contract.Status != JobContractStatus.HireCancelled)
            {
                return Result.Success; // only the hold of a cancelled hire is released
            }

            payment = await payments.GetByJobContractIdAsync(contract.Id, cancellationToken);
            if (payment is null)
            {
                return Result.Success; // the customer never tried to pay
            }

            var callGateway = payment.BeginVoid(clock.UtcNow);
            await unitOfWork.SaveChangesAsync(cancellationToken); // Voiding, or AuthorizationVoidFailed when nothing can be voided
            await transaction.CommitAsync(cancellationToken);
            if (!callGateway)
            {
                return Result.Success;
            }
        }

        var request = new VoidAuthorizationRequest(payment.VoidIdempotencyKey(), payment.GatewayAuthorizationReference!);
        var result = await PaymentGatewayCaller.CallAsync(
            () => gateway.VoidAuthorizationAsync(request, cancellationToken),
            PaymentAuditTarget.ForEscrow(payment.Id, PaymentOperation.Void, request.IdempotencyKey), audit, clock, logger,
            cancellationToken);

        var now = clock.UtcNow;
        switch (result.Outcome)
        {
            case PaymentGatewayOutcome.Succeeded:
                payment.RecordVoidSucceeded(result.Reference!, now);
                break;

            case PaymentGatewayOutcome.Declined:
                payment.RecordVoidDeclined(result.FailureCode!, now);
                break;

            default:
                if (payment.RecordVoidOutcomeUnknown(options.Value.PaymentMaxRetries, now) == GatewayRetryDecision.Retry)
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

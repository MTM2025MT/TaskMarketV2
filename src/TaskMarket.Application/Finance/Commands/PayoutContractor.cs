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
/// 2.25 System PayoutContractor (calls the gateway; sent by P20) -> PlatformFeeDeducted + ContractorPaidOut /
/// ContractorPayoutFailed. Carries the attempt it belongs to and does nothing once the state moved on (D-041).
/// The first attempt creates the Payout from the escrow (D-089: only a Released escrow, or the contractor's part of a
/// PartiallyRefunded one, D-118, is paid out), with the fee
/// of PlatformFeePercent (D-100), and saves it before the gateway is called, so the key exists first. No answer: this same
/// command is sent again after PaymentRetryDelay, so the retry uses the same key and cannot pay twice. A definite refusal:
/// ContractorPayoutFailed, and P20 sends the next attempt with a new key. All retries together are limited by
/// PayoutMaxRetries; then the payout is Failed with NeedsAdmin and the Admins are alerted (D-099, D-088).
/// </summary>
public sealed record PayoutContractor(Guid EscrowPaymentId, int Attempt) : ICommand<ErrorOr<Success>>;

public sealed class PayoutContractorHandler(
    IPayoutRepository payouts,
    IContractorFineRepository fines,
    IEscrowPaymentRepository payments,
    IJobContractRepository contracts,
    IPaymentGateway gateway,
    IPaymentAuditLog audit,
    IJobScheduler scheduler,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options,
    ILogger<PayoutContractorHandler> logger) : ICommandHandler<PayoutContractor, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(PayoutContractor command, CancellationToken cancellationToken)
    {
        var payout = await payouts.GetByEscrowPaymentIdAsync(command.EscrowPaymentId, cancellationToken);
        if (payout is null)
        {
            if (command.Attempt != 1)
            {
                return Result.Success; // only the first attempt creates the payout
            }

            var created = await CreateAsync(command.EscrowPaymentId, cancellationToken);
            if (created.IsError)
            {
                return created.Errors;
            }

            if (created.Value is null)
            {
                return Result.Success; // the escrow is not released: no money may move
            }

            payout = created.Value;
            var taken = await SaveWithFinesAsync(payout, cancellationToken);
            if (taken.IsError)
            {
                return taken.Errors;
            }

            if (payout.Status == PayoutStatus.PaidOut)
            {
                return Result.Success; // fines took everything: nothing to send (D-124)
            }
        }
        else
        {
            if (!payout.BeginAttempt(command.Attempt, clock.UtcNow))
            {
                return Result.Success; // already settled, or another attempt
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var request = new PayoutRequest(payout.IdempotencyKey(), payout.NetAmount, payout.ContractorProfileId);
        var result = await PaymentGatewayCaller.CallAsync(
            () => gateway.PayoutAsync(request, cancellationToken),
            new PaymentAuditTarget(payout.EscrowPaymentId, payout.Id, PaymentOperation.Payout, request.IdempotencyKey), audit, clock,
            logger, cancellationToken);

        var now = clock.UtcNow;
        switch (result.Outcome)
        {
            case PaymentGatewayOutcome.Succeeded:
                payout.RecordSucceeded(command.Attempt, result.Reference!, now);
                break;

            case PaymentGatewayOutcome.Declined:
                payout.RecordDeclined(command.Attempt, result.FailureCode!, options.Value.PayoutMaxRetries, now);
                break;

            default:
                var decision = payout.RecordOutcomeUnknown(command.Attempt, options.Value.PayoutMaxRetries, now);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                if (decision == GatewayRetryDecision.Retry)
                {
                    scheduler.Schedule(command, now + options.Value.PaymentRetryDelay);
                }

                return Result.Success;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }

    /// <summary>
    /// Owner rule 7 (D-124): the contractor's open fines are taken from the new payout, oldest first, after the platform fee and
    /// never below 0, in the transaction that saves the payout. A per-contractor lock keeps two payouts of the same contractor from
    /// taking the same fine (item P); the fines are read after the lock. A payout left at 0 is paid out with no gateway call.
    /// </summary>
    private async Task<ErrorOr<Success>> SaveWithFinesAsync(Payout payout, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginExclusiveTransactionAsync(
            PaymentLocks.ForContractorFines(payout.ContractorProfileId), cancellationToken);
        var now = clock.UtcNow;
        var taken = 0m;
        foreach (var fine in await fines.GetOpenOfContractorAsync(payout.ContractorProfileId, cancellationToken))
        {
            taken += fine.Collect(payout.NetAmount - taken, payout.Id, now);
        }

        if (taken > 0)
        {
            var deducted = payout.DeductFines(taken, now);
            if (deducted.IsError)
            {
                return deducted.Errors;
            }

            payout.CompleteWithoutTransfer(now);
        }

        payouts.Add(payout);
        await unitOfWork.SaveChangesAsync(cancellationToken); // unique per escrow: a duplicate payout rolls the fines back too
        await transaction.CommitAsync(cancellationToken);
        return Result.Success;
    }

    private async Task<ErrorOr<Payout?>> CreateAsync(Guid escrowPaymentId, CancellationToken cancellationToken)
    {
        var payment = await payments.GetByIdAsync(escrowPaymentId, cancellationToken);
        if (payment is null)
        {
            return DomainErrors.EscrowPayment.NotFound;
        }

        if (payment.ContractorPayoutAmount is not { } gross || gross <= 0)
        {
            logger.LogWarning("PayoutContractor ignored for escrow payment {EscrowPaymentId} in status {Status}",
                payment.Id, payment.Status);
            return (Payout?)null;
        }

        var contract = await contracts.GetByIdAsync(payment.JobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        var created = Payout.Create(payment.Id, contract.Id, contract.ContractorProfileId, contract.ContractorAccountId,
            gross, options.Value.PlatformFeePercent, clock.UtcNow);
        return created.IsError ? created.Errors : created.Value;
    }
}

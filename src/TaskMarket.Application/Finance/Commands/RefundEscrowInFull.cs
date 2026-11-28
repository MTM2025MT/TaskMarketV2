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
/// 2.8 System RefundEscrowInFull (calls the gateway) -> EscrowRefunded. Two ways in:
/// <list type="bullet">
/// <item><see cref="JobContractId"/> set (<see cref="ForEndedContract"/>): P14 for a contract whose contractor is at fault
/// (D-113, D-114). Under the contract's payment lock the cause is checked on the contract and the money on the escrow (D-089):
/// a Funded escrow starts Refunding. An escrow in any other state is not touched and the Admins are alerted.</item>
/// <item>Only <see cref="EscrowPaymentId"/>: continue a refund already in progress (D-091, automatic retries, D-112).</item>
/// </list>
/// The refund itself is shared with 2.7 (<see cref="EscrowRefundStep"/>): same key on every retry, at most PaymentMaxRetries,
/// then EscrowRefundFailed and the Admins (D-073).
/// </summary>
public sealed record RefundEscrowInFull(Guid EscrowPaymentId, Guid? JobContractId = null) : ICommand<ErrorOr<Success>>
{
    public static RefundEscrowInFull ForEndedContract(Guid jobContractId) => new(Guid.Empty, jobContractId);
}

/// <summary>
/// 2.7 System RefundEscrowMinusCancellationFee (calls the gateway; sent by P13) -> CancellationFeeCharged +
/// EscrowPartiallyRefunded, or EscrowRefunded when the cancellation was free (D-113). The fee comes from the contract's cancel
/// time, so a late run does not change it (item E). The fee is then paid to the contractor by P20 (D-118).
/// </summary>
public sealed record RefundEscrowMinusCancellationFee(Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class RefundEscrowInFullHandler(EscrowRefundStep refunds) : ICommandHandler<RefundEscrowInFull, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(RefundEscrowInFull command, CancellationToken cancellationToken) =>
        command.JobContractId is { } contractId
            ? refunds.StartAsync(contractId, "RefundEscrowInFull", (c, now) => c.IsFullRefundDueAt(now),
                (c, p, now) => p.BeginFullRefund(c.Id, now, fromDisputeRuling: c.IsDisputeRuling), cancellationToken)
            : refunds.ContinueAsync(command.EscrowPaymentId, cancellationToken);
}

public sealed class RefundEscrowMinusCancellationFeeHandler(EscrowRefundStep refunds, IOptions<MarketplaceOptions> options)
    : ICommandHandler<RefundEscrowMinusCancellationFee, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(RefundEscrowMinusCancellationFee command, CancellationToken cancellationToken) =>
        refunds.StartAsync(command.JobContractId, "RefundEscrowMinusCancellationFee",
            (c, _) => c.Status == JobContractStatus.CancelledByCustomer,
            (c, p, now) => p.BeginRefundMinusCancellationFee(c.Id, c.CancelledAtUtc!.Value, c.ScheduledDateUtc,
                options.Value.CancellationFreeBefore, options.Value.CancellationFeePercent, now),
            cancellationToken);
}

/// <summary>Starting a refund for an ended contract, and the refund call itself, shared by rows 2.7, 2.8 (and 2.23 in 4c).</summary>
public sealed class EscrowRefundStep(
    IJobContractRepository contracts,
    IEscrowPaymentRepository payments,
    IPaymentGateway gateway,
    IPaymentAuditLog audit,
    INotificationService notifications,
    IJobScheduler scheduler,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options,
    ILogger<EscrowRefundStep> logger)
{
    /// <summary>
    /// Checks the cause on the contract and starts the refund on the escrow, under the contract's payment lock (D-074), then
    /// calls the gateway. Cause gone: nothing (D-041). Escrow not refundable: no money moves, Admins alerted, success (like
    /// ReleaseEscrowFunds, D-098), because the data will not change by itself.
    /// </summary>
    public async ValueTask<ErrorOr<Success>> StartAsync(
        Guid jobContractId,
        string commandName,
        Func<JobContract, DateTime, bool> causeHolds,
        Func<JobContract, EscrowPayment, DateTime, ErrorOr<bool>> begin,
        CancellationToken cancellationToken)
    {
        EscrowPayment payment;
        await using (var transaction = await unitOfWork.BeginExclusiveTransactionAsync(
            PaymentLocks.ForContract(jobContractId), cancellationToken))
        {
            var contract = await contracts.GetByIdAsync(jobContractId, cancellationToken);
            if (contract is null)
            {
                return DomainErrors.JobContract.NotFound;
            }

            if (!causeHolds(contract, clock.UtcNow))
            {
                return Result.Success;
            }

            var found = await payments.GetByJobContractIdAsync(contract.Id, cancellationToken);
            var begun = found is null ? DomainErrors.EscrowPayment.NotFound : begin(contract, found, clock.UtcNow);
            if (begun.IsError)
            {
                logger.LogError("{Command} refused for contract {JobContractId}: {Code}", commandName, contract.Id, begun.FirstError.Code);
                await notifications.NotifyAdminsOfPaymentProblemsAsync(
                    [new PaymentProblem(PaymentProblemKind.RefundRefused, contract.Id, found?.Id,
                        $"The contract is {contract.Status} but its escrow was not refunded: {begun.FirstError.Description}")],
                    cancellationToken);
                return Result.Success;
            }

            payment = found!;
            await unitOfWork.SaveChangesAsync(cancellationToken); // Refunding and its key exist before the gateway is called
            await transaction.CommitAsync(cancellationToken);
            if (!begun.Value)
            {
                return Result.Success; // already refunded
            }
        }

        return await CallGatewayAsync(payment, cancellationToken);
    }

    /// <summary>Repeats the refund call of an escrow in Refunding (same key); does nothing once it is settled.</summary>
    public async ValueTask<ErrorOr<Success>> ContinueAsync(Guid escrowPaymentId, CancellationToken cancellationToken)
    {
        var payment = await payments.GetByIdAsync(escrowPaymentId, cancellationToken);
        if (payment is null)
        {
            return DomainErrors.EscrowPayment.NotFound;
        }

        return payment.Status != EscrowPaymentStatus.Refunding
            ? Result.Success
            : await CallGatewayAsync(payment, cancellationToken);
    }

    private async ValueTask<ErrorOr<Success>> CallGatewayAsync(EscrowPayment payment, CancellationToken cancellationToken)
    {
        var request = new RefundPaymentRequest(payment.RefundIdempotencyKey(), payment.RefundAmountDue, payment.GatewayCaptureReference!);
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
                    scheduler.Schedule(new RefundEscrowInFull(payment.Id), now + options.Value.PaymentRetryDelay);
                    return Result.Success;
                }

                break;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

/// <summary>
/// 2.23 System SplitEscrowFunds (calls the gateway for the customer part; sent by P21) -> EscrowSplit (triggers P20). Owner rule
/// 5 (D-122): contractor part = round(amount × percent / 100), customer part = the rest; the platform fee is taken from the
/// contractor part only, at payout (D-100). Acts only for a contract resolved with a split (D-041).
/// </summary>
public sealed record SplitEscrowFunds(Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class SplitEscrowFundsHandler(EscrowRefundStep refunds) : ICommandHandler<SplitEscrowFunds, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(SplitEscrowFunds command, CancellationToken cancellationToken) =>
        refunds.StartAsync(command.JobContractId, "SplitEscrowFunds",
            (c, _) => c.IsDisputeRuling && c.DisputeOutcome == DisputeOutcome.WithSplit,
            (c, p, now) => p.BeginSplit(c.Id, c.DisputeContractorPercent!.Value, now), cancellationToken);
}

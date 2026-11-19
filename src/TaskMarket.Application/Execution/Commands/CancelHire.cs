using ErrorOr;
using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Execution.Commands;

/// <summary>
/// 2.3 System CancelHire (sent by the P10 timer, and by <c>RecheckHireAfterPaymentChangePolicy</c>) -> HireCancelled.
/// Does nothing if the escrow is funded or the state has moved on. Runs under the contract's payment lock, so it cannot
/// overlap the start of a capture or a confirmation (D-074, D-086).
/// <list type="bullet">
/// <item>Capture still being retried after the window: wait PaymentRetryDelay and check again (D-073).</item>
/// <item>Capture or authorization waiting for confirmation: wait until the confirmation deadline (ScheduledDate minus
/// PaymentConfirmationCutoff); at the deadline cancel with PaymentUnconfirmed, even before the window ends (D-086, D-094).</item>
/// <item>Otherwise: the normal P10 rule (cancel after the window unless funded).</item>
/// </list>
/// Cancelling is a money decision, so it reads the escrow, the source of truth (D-089), not the contract's Funded copy.
/// The escrow is only read here (spec section 4).
/// </summary>
public sealed record CancelHire(Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class CancelHireHandler(
    IJobContractRepository contracts,
    IEscrowPaymentRepository payments,
    IJobScheduler scheduler,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options) : ICommandHandler<CancelHire, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(CancelHire command, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginExclusiveTransactionAsync(
            PaymentLocks.ForContract(command.JobContractId), cancellationToken);

        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        var now = clock.UtcNow;
        var payment = await payments.GetByJobContractIdAsync(contract.Id, cancellationToken);
        var awaitingPayment = contract.Status == JobContractStatus.AwaitingPayment;

        if (payment?.Status == EscrowPaymentStatus.Capturing && awaitingPayment && now >= contract.PaymentDueAtUtc)
        {
            scheduler.Schedule(command, now + options.Value.PaymentRetryDelay);
            return Result.Success;
        }

        ErrorOr<Success> result;
        if (payment?.IsAwaitingConfirmation == true && awaitingPayment)
        {
            var deadline = contract.ConfirmationDeadline(options.Value.PaymentConfirmationCutoff);
            if (now < deadline)
            {
                scheduler.Schedule(command, deadline);
                return Result.Success;
            }

            result = contract.CancelHireForUnconfirmedPayment(deadline, now);
        }
        else
        {
            result = contract.CancelHire(payment?.Status == EscrowPaymentStatus.Funded, now);
        }

        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}

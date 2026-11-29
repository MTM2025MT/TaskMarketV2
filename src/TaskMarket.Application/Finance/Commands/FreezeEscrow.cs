using ErrorOr;
using Mediator;
using Microsoft.Extensions.Logging;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Finance.Commands;

/// <summary>
/// 2.20 System FreezeEscrow -> EscrowFrozen (sent by P18 on DisputeRaised). Under the contract's payment lock (D-074). Acts only
/// while the contract is in its open dispute: a late FreezeEscrow after the ruling does nothing (item M). An escrow that is not
/// Funded is not touched and the Admins are alerted (like D-098).
/// </summary>
public sealed record FreezeEscrow(Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class FreezeEscrowHandler(
    IJobContractRepository contracts,
    IEscrowPaymentRepository payments,
    INotificationService notifications,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<FreezeEscrowHandler> logger) : ICommandHandler<FreezeEscrow, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(FreezeEscrow command, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginExclusiveTransactionAsync(
            PaymentLocks.ForContract(command.JobContractId), cancellationToken);
        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        if (contract.Status != JobContractStatus.Disputed)
        {
            return Result.Success; // ruled already, or never disputed
        }

        var payment = await payments.GetByJobContractIdAsync(contract.Id, cancellationToken);
        var frozen = payment is null ? DomainErrors.EscrowPayment.NotFound : payment.Freeze(contract.Id, clock.UtcNow);
        if (frozen.IsError)
        {
            logger.LogError("FreezeEscrow refused for contract {JobContractId}: {Code}", contract.Id, frozen.FirstError.Code);
            await notifications.NotifyAdminsOfPaymentProblemsAsync(
                [new PaymentProblem(PaymentProblemKind.FreezeRefused, contract.Id, payment?.Id,
                    $"The contract is in a dispute but its escrow could not be frozen: {frozen.FirstError.Description}")],
                cancellationToken);
            return Result.Success;
        }

        if (frozen.Value)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return Result.Success;
    }
}

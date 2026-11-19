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
/// 2.3 System CancelHire (sent by the P10 timer) -> HireCancelled. Does nothing if the escrow is funded or the state has
/// moved on. Runs under the contract's payment lock, so it cannot overlap the start of a capture (D-074). While a capture
/// has an unknown outcome the money may have moved, so the decision waits and is retried after PaymentRetryDelay; the
/// wait ends when the capture is settled or gives up after PaymentMaxRetries (D-073). This is a money decision, so it
/// reads the escrow, the source of truth (D-089), not the contract's Funded copy: a funding not yet copied by
/// MarkContractFunded still stops the cancellation. The escrow is only read here (spec section 4).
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
        if (payment?.Status == EscrowPaymentStatus.Capturing
            && contract.Status == JobContractStatus.AwaitingPayment
            && now >= contract.PaymentDueAtUtc)
        {
            scheduler.Schedule(command, now + options.Value.PaymentRetryDelay);
            return Result.Success;
        }

        var result = contract.CancelHire(payment?.Status == EscrowPaymentStatus.Funded, now);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}

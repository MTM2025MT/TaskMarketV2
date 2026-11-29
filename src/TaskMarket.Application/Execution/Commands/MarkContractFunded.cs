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

namespace TaskMarket.Application.Execution.Commands;

/// <summary>
/// System MarkContractFunded -> ContractMarkedFunded (D-079, owner request; not in spec section 7). Sent only by
/// <c>MarkContractFundedPolicy</c> on EscrowFunded and never exposed by the API. The escrow is the source of truth
/// (D-089): it is read here, and the copy is refused unless that escrow belongs to the contract, is funded and holds
/// exactly the contract price. A refusal alerts the Admins and is not retried, because the data will not change by itself.
/// </summary>
public sealed record MarkContractFunded(Guid JobContractId, Guid EscrowPaymentId) : ICommand<ErrorOr<Success>>;

public sealed class MarkContractFundedHandler(
    IJobContractRepository contracts,
    IEscrowPaymentRepository payments,
    INotificationService notifications,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options,
    ILogger<MarkContractFundedHandler> logger) : ICommandHandler<MarkContractFunded, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(MarkContractFunded command, CancellationToken cancellationToken)
    {
        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        var payment = await payments.GetByIdAsync(command.EscrowPaymentId, cancellationToken);
        ErrorOr<Success> result = payment is null
            ? DomainErrors.EscrowPayment.NotFound
            : contract.MarkFunded(
                payment.Id, payment.JobContractId, payment.Status == EscrowPaymentStatus.Funded, payment.Amount, options.Value.NoShowGracePeriod,
                clock.UtcNow);

        if (result.IsError)
        {
            logger.LogError(
                "MarkContractFunded refused for contract {JobContractId} and escrow payment {EscrowPaymentId}: {Code}",
                command.JobContractId, command.EscrowPaymentId, result.FirstError.Code);
            await notifications.NotifyAdminsOfPaymentProblemsAsync(
                [new PaymentProblem(PaymentProblemKind.FundingCheckRefused, command.JobContractId, command.EscrowPaymentId,
                    $"The contract was not marked funded: {result.FirstError.Description}")],
                cancellationToken);
            return Result.Success;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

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
/// 2.24 System ReleaseEscrowFunds -> EscrowReleased (sent by P19 after WorkApproved / WorkAutoApproved; triggers P20).
/// The cause must hold (contract WorkApproved), and the escrow, the source of truth for money (D-089), must belong to the
/// contract, be Funded and hold exactly the contract price. Already released: does nothing. Anything else: no money moves,
/// every Admin is emailed (D-088) and the command reports success, because the data will not change by itself (like
/// MarkContractFunded, D-079; D-098). No gateway call: the payout moves the money.
/// </summary>
public sealed record ReleaseEscrowFunds(Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class ReleaseEscrowFundsHandler(
    IJobContractRepository contracts,
    IEscrowPaymentRepository payments,
    INotificationService notifications,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<ReleaseEscrowFundsHandler> logger) : ICommandHandler<ReleaseEscrowFunds, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(ReleaseEscrowFunds command, CancellationToken cancellationToken)
    {
        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        var payment = await payments.GetByJobContractIdAsync(contract.Id, cancellationToken);
        // P19 after approval, and after a ruling for the contractor (D-122): a ruling may release a Frozen escrow (§9).
        ErrorOr<Success> result = !contract.IsReleaseDue
            ? DomainErrors.JobContract.WorkNotApproved
            : payment is null
                ? DomainErrors.EscrowPayment.NotFound
                : payment.Release(contract.Id, contract.Price, clock.UtcNow, fromDisputeRuling: contract.IsDisputeRuling);

        if (result.IsError)
        {
            logger.LogError(
                "ReleaseEscrowFunds refused for contract {JobContractId} (escrow payment {EscrowPaymentId}): {Code}",
                contract.Id, payment?.Id, result.FirstError.Code);
            await notifications.NotifyAdminsOfPaymentProblemsAsync(
                [new PaymentProblem(PaymentProblemKind.ReleaseRefused, contract.Id, payment?.Id,
                    $"The approved work was not paid out because the escrow could not be released: {result.FirstError.Description}")],
                cancellationToken);
            return Result.Success;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

using ErrorOr;
using Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Finance.Abstractions;

namespace TaskMarket.Application.Finance.Commands;

/// <summary>
/// System ReconcileEscrowFunding (daily Hangfire job, D-087; owner request, not in spec section 7). Every Funded contract
/// must have a Funded escrow of the contract price, and every Funded escrow a Funded contract. Any mismatch, and any
/// capture or void stuck in progress, is sent to the Admins in one alert. Changes no state. Returns the number found.
/// </summary>
public sealed record ReconcileEscrowFunding : ICommand<ErrorOr<int>>;

public sealed class ReconcileEscrowFundingHandler(
    IEscrowReconciliationReader reader,
    INotificationService notifications,
    IClock clock,
    IOptions<PaymentReconciliationOptions> options,
    ILogger<ReconcileEscrowFundingHandler> logger) : ICommandHandler<ReconcileEscrowFunding, ErrorOr<int>>
{
    public async ValueTask<ErrorOr<int>> Handle(ReconcileEscrowFunding command, CancellationToken cancellationToken)
    {
        var problems = await reader.FindMismatchesAsync(clock.UtcNow - options.Value.GracePeriod, cancellationToken);
        if (problems.Count > 0)
        {
            logger.LogError("Payment reconciliation found {Count} contracts whose escrow needs an Admin", problems.Count);
            await notifications.NotifyAdminsOfPaymentProblemsAsync(problems, cancellationToken);
        }

        return problems.Count;
    }
}

namespace TaskMarket.Application.Common.Abstractions;

/// <summary>Notifications to customers and contractors (spec section 12). Implemented with email for now (D-046).</summary>
public interface INotificationService
{
    /// <summary>1.11: tell matched contractors about a published task.</summary>
    Task NotifyTaskMatchedAsync(Guid taskId, IReadOnlyList<Guid> contractorProfileIds, CancellationToken cancellationToken);

    Task NotifyDirectOfferReceivedAsync(Guid directOfferId, Guid taskId, Guid contractorAccountId, CancellationToken cancellationToken);

    /// <summary>D-062: tell contractors that their open offer or bid ended because the task was cancelled.</summary>
    Task NotifyTaskCancelledAsync(Guid taskId, IReadOnlyList<Guid> contractorAccountIds, CancellationToken cancellationToken);

    Task NotifyContractorHiredAsync(
        Guid jobContractId, Guid taskId, Guid customerAccountId, Guid contractorAccountId, CancellationToken cancellationToken);

    /// <summary>2.2: tell both sides that the money is in escrow.</summary>
    Task NotifyEscrowFundedAsync(Guid jobContractId, CancellationToken cancellationToken);

    /// <summary>2.2: tell the customer that the capture failed and they can pay again within the payment window.</summary>
    Task NotifyEscrowFundingFailedAsync(Guid jobContractId, CancellationToken cancellationToken);

    /// <summary>2.3: tell both sides that the hire was cancelled because escrow was not funded in time.</summary>
    Task NotifyHireCancelledAsync(
        Guid taskId, Guid customerAccountId, Guid contractorAccountId, CancellationToken cancellationToken);
}

namespace TaskMarket.Application.Common.Abstractions;

/// <summary>Notifications to customers, contractors and Admins (spec section 12). Implemented with email for now (D-046).</summary>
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

    /// <summary>
    /// 2.2: tell the customer that the capture failed. After a definite decline they can pay again within the payment
    /// window; when the outcome is unknown they must not pay again, because an Admin is checking it (D-073).
    /// </summary>
    Task NotifyEscrowFundingFailedAsync(Guid jobContractId, bool outcomeUnknown, CancellationToken cancellationToken);

    /// <summary>2.3: tell both sides that the hire was cancelled because escrow was not funded in time.</summary>
    Task NotifyHireCancelledAsync(
        Guid taskId, Guid customerAccountId, Guid contractorAccountId, CancellationToken cancellationToken);

    /// <summary>D-088: alert every Admin account about payments that need a person to check them.</summary>
    Task NotifyAdminsOfPaymentProblemsAsync(IReadOnlyList<PaymentProblem> problems, CancellationToken cancellationToken);
}

public enum PaymentProblemKind
{
    /// <summary>A capture never got an answer within PaymentMaxRetries; the money may or may not have moved (D-073).</summary>
    CaptureOutcomeUnknown = 1,

    /// <summary>An authorization hold of a cancelled hire could not be released (D-083).</summary>
    VoidFailed = 2,

    /// <summary>MarkContractFunded refused to copy the escrow state to the contract (D-089).</summary>
    FundingCheckRefused = 3,

    /// <summary>The daily reconciliation found a contract and its escrow that disagree (D-089).</summary>
    ReconciliationMismatch = 4,
}

/// <summary>One payment that needs an Admin. Never contains payment method tokens or gateway references.</summary>
public sealed record PaymentProblem(PaymentProblemKind Kind, Guid JobContractId, Guid? EscrowPaymentId, string Detail);

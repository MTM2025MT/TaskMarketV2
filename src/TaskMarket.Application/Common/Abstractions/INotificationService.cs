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
    /// 2.2 (and D-094): tell the customer that the payment did not go through and they can pay again within the payment
    /// window. Nothing is sent when the hire is cancelled or the window is over (the cancellation email follows instead).
    /// </summary>
    Task NotifyEscrowFundingFailedAsync(Guid jobContractId, CancellationToken cancellationToken);

    /// <summary>
    /// 2.3: tell both sides that the hire was cancelled, either because escrow was not funded in time or, when
    /// <paramref name="paymentUnconfirmed"/>, because the payment could not be confirmed before the job (D-086).
    /// </summary>
    Task NotifyHireCancelledAsync(
        Guid taskId, Guid customerAccountId, Guid contractorAccountId, bool paymentUnconfirmed, CancellationToken cancellationToken);

    /// <summary>D-091: tell the customer that their payment was refunded in full.</summary>
    Task NotifyEscrowRefundedAsync(Guid jobContractId, CancellationToken cancellationToken);

    /// <summary>2.13 (D-106): tell the customer that the contractor started the work.</summary>
    Task NotifyWorkStartedAsync(Guid jobContractId, CancellationToken cancellationToken);

    /// <summary>2.14 (D-106): ask the customer to approve or request a revision before <paramref name="autoApproveAtUtc"/>.</summary>
    Task NotifyWorkCompletedAsync(Guid jobContractId, DateTime autoApproveAtUtc, CancellationToken cancellationToken);

    /// <summary>2.17 (D-106): tell the contractor that the customer asked for revision number <paramref name="revisionCount"/>.</summary>
    Task NotifyRevisionRequestedAsync(Guid jobContractId, int revisionCount, CancellationToken cancellationToken);

    /// <summary>2.15 / 2.16 (D-106): tell the contractor that the work was approved, by the customer or automatically.</summary>
    Task NotifyWorkApprovedAsync(Guid jobContractId, bool automatically, CancellationToken cancellationToken);

    /// <summary>2.25 (D-106): tell the contractor that the payout was sent, with the net amount and the platform fee.</summary>
    Task NotifyContractorPaidOutAsync(Guid payoutId, CancellationToken cancellationToken);

    /// <summary>Phase 4 (D-126): tell the parties that the contract ended or needs them; the text depends on <paramref name="notice"/>.</summary>
    Task NotifyContractNoticeAsync(Guid jobContractId, ContractNotice notice, CancellationToken cancellationToken);

    /// <summary>D-114: remind the contractor at the ScheduledDate to press StartWork before <paramref name="noShowAtUtc"/>.</summary>
    Task NotifyStartWorkReminderAsync(Guid jobContractId, DateTime noShowAtUtc, CancellationToken cancellationToken);

    /// <summary>2.7 (D-126): tell the customer what was refunded and what the cancellation fee was.</summary>
    Task NotifyEscrowPartiallyRefundedAsync(
        Guid jobContractId, decimal refundedAmount, decimal fee, CancellationToken cancellationToken);

    /// <summary>2.10 (D-126): tell the customer about a new discount credit.</summary>
    Task NotifyDiscountCreditIssuedAsync(
        Guid customerAccountId, decimal amount, decimal balance, CancellationToken cancellationToken);

    /// <summary>2.19 (D-126): tell the other side and every Admin that a dispute was raised.</summary>
    Task NotifyDisputeRaisedAsync(Guid disputeTicketId, Guid jobContractId, bool raisedByCustomer, CancellationToken cancellationToken);

    /// <summary>2.9 (D-126): tell the contractor about a warning, a fine or a suspension.</summary>
    Task NotifyContractorPenalizedAsync(
        Guid contractorAccountId, string level, int penaltyCount, decimal fineAmount, CancellationToken cancellationToken);

    /// <summary>D-125 (D-126): tell the contractor that an Admin lifted his suspension.</summary>
    Task NotifyContractorSuspensionLiftedAsync(Guid contractorAccountId, CancellationToken cancellationToken);

    /// <summary>D-088: alert every Admin account about payments that need a person to check them.</summary>
    Task NotifyAdminsOfPaymentProblemsAsync(IReadOnlyList<PaymentProblem> problems, CancellationToken cancellationToken);
}

public enum PaymentProblemKind
{
    /// <summary>A capture stayed unknown for PaymentConfirmationMaxDuration; the money may or may not have moved (D-086).</summary>
    CaptureUnconfirmed = 1,

    /// <summary>An authorization hold could not be released (D-083).</summary>
    VoidFailed = 2,

    /// <summary>MarkContractFunded refused to copy the escrow state to the contract (D-089).</summary>
    FundingCheckRefused = 3,

    /// <summary>The daily reconciliation found a contract and its escrow that disagree (D-089).</summary>
    ReconciliationMismatch = 4,

    /// <summary>The automatic refund of a confirmed capture for a cancelled hire failed (D-091).</summary>
    RefundFailed = 5,

    /// <summary>ReleaseEscrowFunds refused: the approved contract and its escrow disagree (D-098).</summary>
    ReleaseRefused = 6,

    /// <summary>The contractor payout failed after PayoutMaxRetries (D-099).</summary>
    PayoutFailed = 7,

    /// <summary>A contract ended but its escrow could not be refunded: it was not Funded, or it needs an Admin (D-113).</summary>
    RefundRefused = 8,

    /// <summary>A dispute was raised but its escrow could not be frozen (D-121).</summary>
    FreezeRefused = 9,
}

/// <summary>One payment that needs an Admin. Never contains payment method tokens or gateway references.</summary>
public sealed record PaymentProblem(PaymentProblemKind Kind, Guid JobContractId, Guid? EscrowPaymentId, string Detail);

/// <summary>What happened to a contract, for <see cref="INotificationService.NotifyContractNoticeAsync"/> (D-126).</summary>
public enum ContractNotice
{
    /// <summary>2.4: both sides; the customer gets the money back minus a late fee, which goes to the contractor.</summary>
    CancelledByCustomer = 1,

    /// <summary>2.5: both sides; the customer gets everything back and may repost the task.</summary>
    CancelledByContractor = 2,

    /// <summary>2.6: both sides; the customer gets everything back, a discount credit, and may repost the task.</summary>
    ContractorNoShow = 3,

    /// <summary>2.18: the contractor, with the dispute deadline.</summary>
    WorkRejected = 4,

    /// <summary>2.22: both sides; the contractor is paid.</summary>
    DisputeResolvedForContractor = 5,

    /// <summary>2.22: both sides; the customer gets everything back and may repost the task.</summary>
    DisputeResolvedForCustomer = 6,

    /// <summary>2.22: both sides; the money is split.</summary>
    DisputeResolvedWithSplit = 7,

    /// <summary>D-125: both sides; the customer gets everything back and the task is back in his drafts.</summary>
    CancelledForSuspension = 8,
}

using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Execution;

public enum JobContractStatus
{
    /// <summary>Created by HireContractor; the customer is asked to pay.</summary>
    AwaitingPayment = 1,

    /// <summary>2.3 CancelHire: escrow was not funded within the payment window. Terminal.</summary>
    HireCancelled = 2,

    /// <summary>
    /// MarkContractFunded, sent only by the policy on EscrowFunded (D-079). A copy for workflow decisions such as StartWork;
    /// the source of truth for money stays EscrowPayment (D-089).
    /// </summary>
    Funded = 3,

    /// <summary>2.13 StartWork, or 2.17 RequestRevision sent the work back (D-095).</summary>
    WorkStarted = 4,

    /// <summary>2.14 CompleteWork: waits for the customer to approve or ask for a revision (P16 timer, D-096).</summary>
    WorkCompleted = 5,

    /// <summary>2.15 ApproveWork or 2.16 AutoApproveWork (see ApprovedAutomatically). Final for the work (D-095).</summary>
    WorkApproved = 6,

    /// <summary>2.4 CancelTask after funding, before the work started (D-113). Terminal.</summary>
    CancelledByCustomer = 7,

    /// <summary>2.5 WithdrawFromTask after funding, before the work started (D-113). Terminal.</summary>
    CancelledByContractor = 8,

    /// <summary>2.6 MarkContractorNoShow: still Funded at NoShowAtUtc (D-114). Terminal.</summary>
    ContractorNoShow = 9,

    /// <summary>
    /// 2.18 RejectWork. Either side may raise a dispute until DisputeWindowEndsAtUtc; without one the rejection stands: full
    /// refund, no penalty, task Closed (owner rule 1, D-119). The auto-approve timer does nothing here (D-120).
    /// </summary>
    WorkRejected = 10,

    /// <summary>2.21 MarkContractDisputed: the §6 "disputed flag" as a status (D-121). Stops auto-approve and the P17 refund.</summary>
    Disputed = 11,

    /// <summary>2.22 ResolveDispute by an Admin; <see cref="JobContract.DisputeOutcome"/> says how (D-122). Terminal.</summary>
    DisputeResolved = 12,

    /// <summary>Cancelled because the contractor was suspended, by the system or an Admin (D-125). Terminal.</summary>
    CancelledForSuspension = 13,
}

/// <summary>2.22 ResolveDispute (owner rule 5, D-122).</summary>
public enum DisputeOutcome
{
    /// <summary>Release and payout to the contractor.</summary>
    ForContractor = 1,

    /// <summary>Full refund to the customer, contractor penalized, task Closed.</summary>
    ForCustomer = 2,

    /// <summary>Customer part refunded, contractor part paid out (contractor percent 1–99).</summary>
    WithSplit = 3,
}

/// <summary>Where the agreement came from.</summary>
public enum HireSource
{
    DirectOffer = 1,
    Bid = 2,
}

/// <summary>1.21 HireContractor (triggers P10). <paramref name="PaymentDueAtUtc"/> is the end of the payment window (D-076).</summary>
public sealed record ContractorHired(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ScheduledDateUtc,
    DateTime PaymentDueAtUtc) : DomainEvent;

/// <summary>
/// 2.3 CancelHire (triggers P9). <paramref name="PaymentUnconfirmed"/> is true when the hire was cancelled at the
/// confirmation deadline because the payment could not be confirmed (D-086), not because nobody paid.
/// </summary>
public sealed record HireCancelled(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    bool PaymentUnconfirmed = false) : DomainEvent;

/// <summary>
/// MarkContractFunded (D-079): the contract's own copy of "escrow funded", checked against the escrow. Triggers P12
/// (D-114): <paramref name="NoShowAtUtc"/> is when the no-show timer fires; the StartWork reminder fires at
/// <paramref name="ScheduledDateUtc"/>. Both are null in events written before Phase 4b.
/// </summary>
public sealed record ContractMarkedFunded(
    Guid JobContractId,
    Guid TaskId,
    Guid EscrowPaymentId,
    decimal Amount,
    DateTime? ScheduledDateUtc = null,
    DateTime? NoShowAtUtc = null,
    Guid? ContractorProfileId = null) : DomainEvent;

/// <summary>2.4 CancelTask (triggers P13 and P22, D-116). <paramref name="CancelledAtUtc"/> decides the fee (D-113).</summary>
public sealed record TaskCancelledByCustomer(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ScheduledDateUtc,
    DateTime CancelledAtUtc) : DomainEvent;

/// <summary>2.5 WithdrawFromTask (triggers P14 and P22).</summary>
public sealed record TaskCancelledByContractor(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ScheduledDateUtc,
    DateTime CancelledAtUtc) : DomainEvent;

/// <summary>2.6 MarkContractorNoShow (triggers P14, P15 and P22).</summary>
public sealed record ContractorNoShow(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ScheduledDateUtc) : DomainEvent;

/// <summary>
/// 2.18 RejectWork (triggers P17 and P22 at <paramref name="DisputeWindowEndsAtUtc"/>, D-119). Until then either side may raise
/// a dispute.
/// </summary>
public sealed record WorkRejected(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime DisputeWindowEndsAtUtc) : DomainEvent;

/// <summary>2.21 MarkContractDisputed (D-121): stops auto-approve and the refund of a rejection.</summary>
public sealed record ContractMarkedDisputed(Guid JobContractId, Guid TaskId, Guid DisputeTicketId) : DomainEvent;

/// <summary>
/// D-125: the contract of a suspended contractor was cancelled, by the suspension sweep or by an Admin
/// (<paramref name="CancelledByAdminAccountId"/>). Full refund, no fee, no penalty, task back to Draft.
/// </summary>
public sealed record ContractCancelledForSuspension(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    Guid? CancelledByAdminAccountId) : DomainEvent;

/// <summary>D-114 (owner addition): at ScheduledDate the contractor is reminded to press StartWork before NoShowAtUtc.</summary>
public sealed record StartWorkReminderDue(
    Guid JobContractId,
    Guid TaskId,
    Guid ContractorAccountId,
    DateTime ScheduledDateUtc,
    DateTime NoShowAtUtc) : DomainEvent;

/// <summary>2.13 StartWork.</summary>
public sealed record WorkStarted(
    Guid JobContractId, Guid TaskId, Guid CustomerAccountId, Guid ContractorAccountId) : DomainEvent;

/// <summary>
/// 2.14 CompleteWork (triggers P16). <paramref name="AutoApproveAtUtc"/> is when AutoApproveWork may approve this completion
/// (D-096); <paramref name="RevisionCount"/> is the number of revisions asked before it.
/// </summary>
public sealed record WorkCompleted(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorAccountId,
    int RevisionCount,
    DateTime AutoApproveAtUtc) : DomainEvent;

/// <summary>2.15 ApproveWork (triggers P19 and MarkTaskCompleted, D-107).</summary>
public sealed record WorkApproved(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price) : DomainEvent;

/// <summary>2.16 AutoApproveWork (triggers P19 and MarkTaskCompleted, D-107).</summary>
public sealed record WorkAutoApproved(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price) : DomainEvent;

/// <summary>2.17 RequestRevision: the work goes back to WorkStarted; <paramref name="RevisionCount"/> counts this one.</summary>
public sealed record RevisionRequested(
    Guid JobContractId, Guid TaskId, Guid CustomerAccountId, Guid ContractorAccountId, int RevisionCount) : DomainEvent;

/// <summary>
/// Contract after hire (spec section 6). Phase 3a adds the payment window, CancelHire and MarkContractFunded; Phase 3b adds
/// the work, rows 2.13 to 2.17. Cancel after funding, no-show, reject and dispute come in Phase 4.
/// </summary>
public sealed class JobContract : AggregateRoot<Guid>
{
    public Guid TaskId { get; private set; }
    public Guid CustomerAccountId { get; private set; }
    public Guid ContractorProfileId { get; private set; }
    public Guid ContractorAccountId { get; private set; }
    public decimal Price { get; private set; }
    public DateTime ScheduledDateUtc { get; private set; }
    public HireSource Source { get; private set; }

    /// <summary>The accepted DirectOffer or Bid. Unique: hiring twice from the same agreement is a no-op.</summary>
    public Guid SourceId { get; private set; }

    public JobContractStatus Status { get; private set; }
    public DateTime HiredAtUtc { get; private set; }

    /// <summary>Hire time + PaymentWindow, fixed at hire so a later configuration change does not move it (D-076).</summary>
    public DateTime PaymentDueAtUtc { get; private set; }

    public DateTime? HireCancelledAtUtc { get; private set; }

    /// <summary>When MarkContractFunded ran (D-079).</summary>
    public DateTime? FundedAtUtc { get; private set; }

    public DateTime? WorkStartedAtUtc { get; private set; }

    /// <summary>The latest CompleteWork.</summary>
    public DateTime? WorkCompletedAtUtc { get; private set; }

    /// <summary>
    /// Set at every CompleteWork to completion + AutoApproveAfter and cleared when the work moves on (D-096). AutoApproveWork
    /// does nothing before it, so a timer left from before a revision cannot approve a later completion.
    /// </summary>
    public DateTime? AutoApproveAtUtc { get; private set; }

    /// <summary>Revisions asked so far (2.17). Never goes down.</summary>
    public int RevisionCount { get; private set; }

    public DateTime? ApprovedAtUtc { get; private set; }

    /// <summary>True when 2.16 AutoApproveWork approved the work, false for the customer's 2.15 ApproveWork.</summary>
    public bool ApprovedAutomatically { get; private set; }

    /// <summary>2.4 / 2.5: when the customer cancelled or the contractor withdrew (D-113).</summary>
    public DateTime? CancelledAtUtc { get; private set; }

    /// <summary>
    /// D-114: max(ScheduledDate, funded time) + NoShowGracePeriod, fixed when the contract is funded. MarkContractorNoShow does
    /// nothing before it, so the contractor always gets the full grace period, also when the money arrived late.
    /// </summary>
    public DateTime? NoShowAtUtc { get; private set; }

    /// <summary>D-114: the StartWork reminder was sent (at most once).</summary>
    public DateTime? StartWorkReminderSentAtUtc { get; private set; }

    /// <summary>The contract is Funded or in a later work state (D-104).</summary>
    public bool IsFundedOrLater => Status is JobContractStatus.Funded or JobContractStatus.WorkStarted
        or JobContractStatus.WorkCompleted or JobContractStatus.WorkApproved;

    /// <summary>
    /// D-117: statuses in which the contract has ended without the work being approved. Such a contract is not active: its
    /// contractor no longer sees the task's private details, and the task can be closed or returned to draft.
    /// </summary>
    public static readonly JobContractStatus[] EndedStatuses =
    [
        JobContractStatus.HireCancelled, JobContractStatus.CancelledByCustomer, JobContractStatus.CancelledByContractor,
        JobContractStatus.ContractorNoShow, JobContractStatus.WorkRejected, JobContractStatus.DisputeResolved,
        JobContractStatus.CancelledForSuspension,
    ];

    /// <summary>2.18: when the customer rejected the work.</summary>
    public DateTime? RejectedAtUtc { get; private set; }

    /// <summary>Rejection + DisputeWindowAfterRejection, fixed at the rejection (D-119).</summary>
    public DateTime? DisputeWindowEndsAtUtc { get; private set; }

    public DateTime? DisputedAtUtc { get; private set; }
    public DisputeOutcome? DisputeOutcome { get; private set; }

    /// <summary>The contractor's percent of a split ruling (1–99), D-122.</summary>
    public int? DisputeContractorPercent { get; private set; }

    public DateTime? DisputeResolvedAtUtc { get; private set; }

    /// <summary>D-125: the Admin who cancelled this contract of a suspended contractor (null for the system sweep).</summary>
    public Guid? CancelledByAdminAccountId { get; private set; }

    /// <summary>
    /// Active until it ends. An approved contract stays active: its task stays with its contractor. A rejected contract is not
    /// active (its contractor no longer sees the address); a dispute makes it active again until the ruling.
    /// </summary>
    public bool IsActive => !EndedStatuses.Contains(Status);

    /// <summary>D-119: rejected and nobody raised a dispute before the window ended: the rejection stands.</summary>
    public bool RejectionStandsAt(DateTime nowUtc) =>
        Status == JobContractStatus.WorkRejected && nowUtc >= DisputeWindowEndsAtUtc;

    /// <summary>
    /// D-116: the contract ended after funding without work paid to the contractor in full, so its task is closed (CloseTask,
    /// 2.11) and the customer may repost it: cancel, withdrawal, no-show, a rejection that stands, a ruling for the customer
    /// or a split.
    /// </summary>
    public bool HasEndedWithoutApprovalAt(DateTime nowUtc) =>
        Status is JobContractStatus.CancelledByCustomer or JobContractStatus.CancelledByContractor or JobContractStatus.ContractorNoShow
        || (Status == JobContractStatus.DisputeResolved && DisputeOutcome != Execution.DisputeOutcome.ForContractor)
        || RejectionStandsAt(nowUtc);

    /// <summary>
    /// The whole escrow goes back to the customer (RefundEscrowInFull): the contractor is at fault (P14, D-113, D-114), the
    /// customer won the dispute (D-122), the rejection stands (P17, D-119), or the contractor was suspended (D-125). The
    /// refund reads the escrow for the money (D-089); this is only the cause.
    /// </summary>
    public bool IsFullRefundDueAt(DateTime nowUtc) =>
        Status is JobContractStatus.CancelledByContractor or JobContractStatus.ContractorNoShow
            or JobContractStatus.CancelledForSuspension
        || (Status == JobContractStatus.DisputeResolved && DisputeOutcome == Execution.DisputeOutcome.ForCustomer)
        || RejectionStandsAt(nowUtc);

    /// <summary>P19: the escrow is released after approval, or after a ruling for the contractor (D-122).</summary>
    public bool IsReleaseDue => Status == JobContractStatus.WorkApproved
        || (Status == JobContractStatus.DisputeResolved && DisputeOutcome == Execution.DisputeOutcome.ForContractor);

    /// <summary>The money decision comes from a ruling: a Frozen escrow may then be released, refunded or split (§9).</summary>
    public bool IsDisputeRuling => Status == JobContractStatus.DisputeResolved;

    private JobContract() { } // EF Core

    /// <summary>1.21 System HireContractor -> ContractorHired (price, scheduled date, customer, contractor, task).</summary>
    public static ErrorOr<JobContract> Hire(
        Guid taskId,
        Guid customerAccountId,
        Guid contractorProfileId,
        Guid contractorAccountId,
        decimal price,
        DateTime scheduledDateUtc,
        HireSource source,
        Guid sourceId,
        TimeSpan paymentWindow,
        DateTime nowUtc)
    {
        if (price <= 0)
        {
            return DomainErrors.JobContract.PriceMustBePositive;
        }

        var contract = new JobContract
        {
            Id = Guid.NewGuid(),
            TaskId = taskId,
            CustomerAccountId = customerAccountId,
            ContractorProfileId = contractorProfileId,
            ContractorAccountId = contractorAccountId,
            Price = price,
            ScheduledDateUtc = scheduledDateUtc,
            Source = source,
            SourceId = sourceId,
            Status = JobContractStatus.AwaitingPayment,
            HiredAtUtc = nowUtc,
            PaymentDueAtUtc = nowUtc + paymentWindow,
        };
        contract.MarkCreated(nowUtc);
        contract.AddDomainEvent(new ContractorHired(contract.Id, taskId, customerAccountId, contractorProfileId,
            contractorAccountId, price, scheduledDateUtc, contract.PaymentDueAtUtc)
        { OccurredOnUtc = nowUtc });
        return contract;
    }

    /// <summary>Guard for 2.1 and 2.2: the contract still waits for payment and the payment window is open.</summary>
    public ErrorOr<Success> EnsureAwaitingPayment(DateTime nowUtc) =>
        Status != JobContractStatus.AwaitingPayment ? DomainErrors.JobContract.NotAwaitingPayment
        : nowUtc >= PaymentDueAtUtc ? DomainErrors.JobContract.PaymentWindowClosed
        : Result.Success;

    /// <summary>
    /// 2.3 System CancelHire -> HireCancelled (sent by the P10 timer). Does nothing if the state has moved on:
    /// the escrow is funded, the hire is already cancelled, or the payment window has not ended.
    /// </summary>
    public ErrorOr<Success> CancelHire(bool escrowFunded, DateTime nowUtc)
    {
        if (Status != JobContractStatus.AwaitingPayment || escrowFunded || nowUtc < PaymentDueAtUtc)
        {
            return Result.Success;
        }

        Cancel(paymentUnconfirmed: false, nowUtc);
        return Result.Success;
    }

    /// <summary>
    /// D-086: the latest moment a payment waiting for confirmation may still be confirmed: ScheduledDate minus
    /// PaymentConfirmationCutoff.
    /// </summary>
    public DateTime ConfirmationDeadline(TimeSpan paymentConfirmationCutoff) => ScheduledDateUtc - paymentConfirmationCutoff;

    /// <summary>
    /// 2.3 System CancelHire -> HireCancelled (PaymentUnconfirmed) when the escrow is still waiting for confirmation at
    /// the confirmation deadline (D-086). This can come before the end of the payment window when the job is soon.
    /// Does nothing before the deadline or once the state has moved on.
    /// </summary>
    public ErrorOr<Success> CancelHireForUnconfirmedPayment(DateTime confirmationDeadlineUtc, DateTime nowUtc)
    {
        if (Status == JobContractStatus.AwaitingPayment && nowUtc >= confirmationDeadlineUtc)
        {
            Cancel(paymentUnconfirmed: true, nowUtc);
        }

        return Result.Success;
    }

    private void Cancel(bool paymentUnconfirmed, DateTime nowUtc)
    {
        Status = JobContractStatus.HireCancelled;
        HireCancelledAtUtc = nowUtc;
        AddDomainEvent(new HireCancelled(
            Id, TaskId, CustomerAccountId, ContractorProfileId, ContractorAccountId, paymentUnconfirmed)
        {
            OccurredOnUtc = nowUtc,
        });
    }

    /// <summary>
    /// System MarkContractFunded -> ContractMarkedFunded (sent only by the policy on EscrowFunded, D-079). The escrow is the
    /// source of truth (D-089), so the copy is refused unless that escrow belongs to this contract, is funded, and holds
    /// exactly the contract price. Allowed after the payment window, because a capture may be confirmed late (D-073).
    /// Already funded: does nothing.
    /// </summary>
    public ErrorOr<Success> MarkFunded(
        Guid escrowPaymentId,
        Guid escrowJobContractId,
        bool escrowIsFunded,
        decimal escrowAmount,
        TimeSpan noShowGracePeriod,
        DateTime nowUtc)
    {
        if (FundedAtUtc is not null)
        {
            return Result.Success; // a late or repeated copy after work started or the contract ended is harmless (D-104)
        }

        if (Status != JobContractStatus.AwaitingPayment)
        {
            return DomainErrors.JobContract.NotAwaitingPayment;
        }

        if (escrowJobContractId != Id)
        {
            return DomainErrors.JobContract.EscrowOfAnotherContract;
        }

        if (!escrowIsFunded)
        {
            return DomainErrors.JobContract.EscrowNotFunded;
        }

        if (escrowAmount != Price)
        {
            return DomainErrors.JobContract.FundedAmountMismatch;
        }

        Status = JobContractStatus.Funded;
        FundedAtUtc = nowUtc;
        NoShowAtUtc = (nowUtc > ScheduledDateUtc ? nowUtc : ScheduledDateUtc) + noShowGracePeriod;
        AddDomainEvent(new ContractMarkedFunded(Id, TaskId, escrowPaymentId, escrowAmount, ScheduledDateUtc, NoShowAtUtc,
            ContractorProfileId)
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    /// <summary>
    /// 2.4 Customer CancelTask -> TaskCancelledByCustomer (triggers P13, P22). Owner rule 9 (D-113): only while Funded; refused
    /// once the work started (also a §9 conflict: the spec allows it until WorkCompleted). The fee is decided later from
    /// <see cref="CancelledAtUtc"/>, by the escrow (D-089).
    /// </summary>
    public ErrorOr<Success> CancelByCustomer(DateTime nowUtc)
    {
        var allowed = EnsureCancellable();
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        Status = JobContractStatus.CancelledByCustomer;
        CancelledAtUtc = nowUtc;
        AddDomainEvent(new TaskCancelledByCustomer(Id, TaskId, CustomerAccountId, ContractorProfileId, ContractorAccountId, Price,
            ScheduledDateUtc, nowUtc)
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    /// <summary>
    /// 2.5 Contractor WithdrawFromTask -> TaskCancelledByContractor (triggers P14, P22). Same rule as CancelTask (D-113): only
    /// while Funded. The customer gets everything back and the contractor is penalized.
    /// </summary>
    public ErrorOr<Success> WithdrawFromTask(DateTime nowUtc)
    {
        var allowed = EnsureCancellable();
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        Status = JobContractStatus.CancelledByContractor;
        CancelledAtUtc = nowUtc;
        AddDomainEvent(new TaskCancelledByContractor(Id, TaskId, CustomerAccountId, ContractorProfileId, ContractorAccountId, Price,
            ScheduledDateUtc, nowUtc)
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    /// <summary>
    /// 2.6 System MarkContractorNoShow -> ContractorNoShow (sent by the P12 timer). Owner rule 3 (D-114): only while Funded
    /// (work not started) and from <see cref="NoShowAtUtc"/>. Does nothing otherwise (D-041): work started, contract ended,
    /// or the timer is early.
    /// </summary>
    public ErrorOr<Success> MarkContractorNoShow(DateTime nowUtc)
    {
        if (Status != JobContractStatus.Funded || NoShowAtUtc is null || nowUtc < NoShowAtUtc)
        {
            return Result.Success;
        }

        Status = JobContractStatus.ContractorNoShow;
        AddDomainEvent(new ContractorNoShow(Id, TaskId, CustomerAccountId, ContractorProfileId, ContractorAccountId, Price,
            ScheduledDateUtc)
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    /// <summary>
    /// System RemindContractorToStartWork -> StartWorkReminderDue (D-114, owner addition). Only while still Funded, from the
    /// ScheduledDate, and once; otherwise nothing happens.
    /// </summary>
    public ErrorOr<Success> RemindToStartWork(DateTime nowUtc)
    {
        if (Status != JobContractStatus.Funded || StartWorkReminderSentAtUtc is not null || NoShowAtUtc is null
            || nowUtc < ScheduledDateUtc)
        {
            return Result.Success;
        }

        StartWorkReminderSentAtUtc = nowUtc;
        AddDomainEvent(new StartWorkReminderDue(Id, TaskId, ContractorAccountId, ScheduledDateUtc, NoShowAtUtc.Value)
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    /// <summary>
    /// 2.18 Customer RejectWork -> WorkRejected (triggers P17 and P22 at the window end). Only in WorkCompleted (§9). The
    /// auto-approve deadline is cleared, so the old P16 timer does nothing (owner rule 2, D-120).
    /// </summary>
    public ErrorOr<Success> RejectWork(TimeSpan disputeWindow, DateTime nowUtc)
    {
        if (Status != JobContractStatus.WorkCompleted)
        {
            return DomainErrors.JobContract.WorkNotCompleted;
        }

        Status = JobContractStatus.WorkRejected;
        RejectedAtUtc = nowUtc;
        DisputeWindowEndsAtUtc = nowUtc + disputeWindow;
        AutoApproveAtUtc = null;
        AddDomainEvent(new WorkRejected(Id, TaskId, CustomerAccountId, ContractorProfileId, ContractorAccountId, Price,
            DisputeWindowEndsAtUtc.Value)
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    /// <summary>
    /// §9 RaiseDispute: only when the contract is WorkCompleted, or WorkRejected before the dispute window ends (D-121).
    /// </summary>
    public ErrorOr<Success> EnsureCanBeDisputed(DateTime nowUtc) => Status switch
    {
        JobContractStatus.WorkCompleted => Result.Success,
        JobContractStatus.WorkRejected when nowUtc < DisputeWindowEndsAtUtc => Result.Success,
        JobContractStatus.WorkRejected => DomainErrors.JobContract.DisputeWindowClosed,
        JobContractStatus.Disputed or JobContractStatus.DisputeResolved => DomainErrors.Dispute.AlreadyExists,
        _ => DomainErrors.JobContract.CannotDispute,
    };

    /// <summary>
    /// 2.21 MarkContractDisputed -> ContractMarkedDisputed. Done by RaiseDispute in the same transaction (D-121), so approve,
    /// auto-approve and the P17 refund see it at once; P18's later MarkContractDisputed then does nothing, also after the ruling.
    /// </summary>
    public ErrorOr<Success> MarkDisputed(Guid disputeTicketId, DateTime nowUtc)
    {
        if (Status is JobContractStatus.Disputed or JobContractStatus.DisputeResolved)
        {
            return Result.Success;
        }

        var allowed = EnsureCanBeDisputed(nowUtc);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        Status = JobContractStatus.Disputed;
        DisputedAtUtc = nowUtc;
        AutoApproveAtUtc = null;
        AddDomainEvent(new ContractMarkedDisputed(Id, TaskId, disputeTicketId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// The contract takes the Admin's ruling in the ruling's transaction (D-122). Raises no event of its own: the DisputeTicket
    /// raises the §7 event (like D-035).
    /// </summary>
    public ErrorOr<Success> RecordDisputeRuling(DisputeOutcome outcome, int? contractorPercent, DateTime nowUtc)
    {
        if (Status != JobContractStatus.Disputed)
        {
            return DomainErrors.JobContract.NotDisputed;
        }

        Status = JobContractStatus.DisputeResolved;
        DisputeOutcome = outcome;
        DisputeContractorPercent = outcome == Execution.DisputeOutcome.WithSplit ? contractorPercent : null;
        DisputeResolvedAtUtc = nowUtc;
        Touch(nowUtc);
        return Result.Success;
    }

    /// <summary>
    /// D-125: cancel a contract of a suspended contractor, by the sweep (<paramref name="adminAccountId"/> null; only Funded
    /// contracts outside the keep window are sent) or by an Admin (any contract after funding and before approval, not in a
    /// dispute or rejection). Full refund follows, no fee, no penalty, task back to Draft.
    /// </summary>
    public ErrorOr<Success> CancelForSuspension(Guid? adminAccountId, DateTime nowUtc)
    {
        if (Status is not (JobContractStatus.Funded or JobContractStatus.WorkStarted or JobContractStatus.WorkCompleted))
        {
            return DomainErrors.JobContract.CannotCancel;
        }

        Status = JobContractStatus.CancelledForSuspension;
        CancelledAtUtc = nowUtc;
        CancelledByAdminAccountId = adminAccountId;
        AutoApproveAtUtc = null;
        AddDomainEvent(new ContractCancelledForSuspension(Id, TaskId, CustomerAccountId, ContractorProfileId, ContractorAccountId,
            Price, adminAccountId)
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    private ErrorOr<Success> EnsureCancellable() =>
        Status is JobContractStatus.WorkStarted or JobContractStatus.WorkCompleted or JobContractStatus.WorkApproved
            ? DomainErrors.JobContract.WorkAlreadyStarted
            : Status != JobContractStatus.Funded
                ? DomainErrors.JobContract.CannotCancel
                : Result.Success;

    /// <summary>
    /// 2.13 Contractor StartWork -> WorkStarted. Rule: only when escrow is funded (the contract's Funded copy, D-079) and work
    /// has not started. No time rule: the spec has none (D-095).
    /// </summary>
    public ErrorOr<Success> StartWork(DateTime nowUtc)
    {
        if (Status is JobContractStatus.WorkStarted or JobContractStatus.WorkCompleted or JobContractStatus.WorkApproved)
        {
            return DomainErrors.JobContract.WorkAlreadyStarted;
        }

        if (Status != JobContractStatus.Funded)
        {
            return DomainErrors.JobContract.NotFunded;
        }

        Status = JobContractStatus.WorkStarted;
        WorkStartedAtUtc = nowUtc;
        AddDomainEvent(new WorkStarted(Id, TaskId, CustomerAccountId, ContractorAccountId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// 2.14 Contractor CompleteWork -> WorkCompleted (triggers P16). Only while WorkStarted, also after a revision. Fixes
    /// AutoApproveAtUtc for this completion (D-096).
    /// </summary>
    public ErrorOr<Success> CompleteWork(TimeSpan autoApproveAfter, DateTime nowUtc)
    {
        if (Status != JobContractStatus.WorkStarted)
        {
            return DomainErrors.JobContract.WorkNotStarted;
        }

        Status = JobContractStatus.WorkCompleted;
        WorkCompletedAtUtc = nowUtc;
        var autoApproveAt = nowUtc + autoApproveAfter;
        AutoApproveAtUtc = autoApproveAt;
        AddDomainEvent(new WorkCompleted(Id, TaskId, CustomerAccountId, ContractorAccountId, RevisionCount, autoApproveAt)
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    /// <summary>2.15 Customer ApproveWork -> WorkApproved (triggers P19). Only in WorkCompleted.</summary>
    public ErrorOr<Success> ApproveWork(DateTime nowUtc)
    {
        if (Status != JobContractStatus.WorkCompleted)
        {
            return DomainErrors.JobContract.WorkNotCompleted;
        }

        Approve(automatically: false, nowUtc);
        return Result.Success;
    }

    /// <summary>
    /// 2.16 System AutoApproveWork -> WorkAutoApproved (sent by the P16 timer). Rule: only if still WorkCompleted (and, from
    /// Phase 4, not disputed). Does nothing once the state moved on (D-041), or before AutoApproveAtUtc of the current
    /// completion (D-096): a timer left from an earlier completion fires too early for the current one.
    /// </summary>
    public ErrorOr<Success> AutoApproveWork(DateTime nowUtc)
    {
        if (Status == JobContractStatus.WorkCompleted && AutoApproveAtUtc is not null && nowUtc >= AutoApproveAtUtc)
        {
            Approve(automatically: true, nowUtc);
        }

        return Result.Success;
    }

    /// <summary>
    /// 2.17 Customer RequestRevision -> RevisionRequested; the state returns to WorkStarted and the contractor completes
    /// again. Rule: only in WorkCompleted and RevisionCount &lt; <paramref name="maxRevisions"/>. After the limit the customer
    /// can only approve (reject and dispute come in Phase 4).
    /// </summary>
    public ErrorOr<Success> RequestRevision(int maxRevisions, DateTime nowUtc)
    {
        if (Status != JobContractStatus.WorkCompleted)
        {
            return DomainErrors.JobContract.WorkNotCompleted;
        }

        if (RevisionCount >= maxRevisions)
        {
            return DomainErrors.JobContract.RevisionLimitReached;
        }

        RevisionCount++;
        Status = JobContractStatus.WorkStarted;
        AutoApproveAtUtc = null;
        AddDomainEvent(new RevisionRequested(Id, TaskId, CustomerAccountId, ContractorAccountId, RevisionCount)
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    private void Approve(bool automatically, DateTime nowUtc)
    {
        Status = JobContractStatus.WorkApproved;
        ApprovedAtUtc = nowUtc;
        ApprovedAutomatically = automatically;
        AutoApproveAtUtc = null;
        if (automatically)
        {
            AddDomainEvent(new WorkAutoApproved(Id, TaskId, CustomerAccountId, ContractorProfileId, ContractorAccountId, Price)
            {
                OccurredOnUtc = nowUtc,
            });
        }
        else
        {
            AddDomainEvent(new WorkApproved(Id, TaskId, CustomerAccountId, ContractorProfileId, ContractorAccountId, Price)
            {
                OccurredOnUtc = nowUtc,
            });
        }
    }
}

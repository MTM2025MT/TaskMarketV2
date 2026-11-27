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

/// <summary>MarkContractFunded (D-079): the contract's own copy of "escrow funded", checked against the escrow.</summary>
public sealed record ContractMarkedFunded(
    Guid JobContractId,
    Guid TaskId,
    Guid EscrowPaymentId,
    decimal Amount) : DomainEvent;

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

    /// <summary>The contract is Funded or in a later work state (D-104).</summary>
    public bool IsFundedOrLater => Status is JobContractStatus.Funded or JobContractStatus.WorkStarted
        or JobContractStatus.WorkCompleted or JobContractStatus.WorkApproved;

    /// <summary>Active until it is cancelled. An approved contract stays active: its task stays with its contractor.</summary>
    public bool IsActive => Status != JobContractStatus.HireCancelled;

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
        Guid escrowPaymentId, Guid escrowJobContractId, bool escrowIsFunded, decimal escrowAmount, DateTime nowUtc)
    {
        if (IsFundedOrLater)
        {
            return Result.Success; // a late or repeated copy after work started is harmless (D-104)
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
        AddDomainEvent(new ContractMarkedFunded(Id, TaskId, escrowPaymentId, escrowAmount) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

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

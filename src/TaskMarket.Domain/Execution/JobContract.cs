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

/// <summary>
/// Contract after hire (spec section 6). Phase 3a adds the payment window, CancelHire and MarkContractFunded; work, cancel
/// and dispute come later.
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

    /// <summary>Active until it is cancelled or finished (finishing comes in later phases).</summary>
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
        if (Status == JobContractStatus.Funded)
        {
            return Result.Success;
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
}

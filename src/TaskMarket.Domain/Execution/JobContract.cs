using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Execution;

public enum JobContractStatus
{
    /// <summary>Created by HireContractor; the customer is asked to pay (Phase 3).</summary>
    AwaitingPayment = 1,
}

/// <summary>Where the agreement came from.</summary>
public enum HireSource
{
    DirectOffer = 1,
    Bid = 2,
}

/// <summary>1.21 HireContractor (triggers P10 in Phase 3).</summary>
public sealed record ContractorHired(
    Guid JobContractId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ScheduledDateUtc) : DomainEvent;

/// <summary>
/// Contract after hire (spec section 6). Phase 2 only creates it (D-044); payment, work, cancel and dispute come later.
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

    /// <summary>Active until it is cancelled or finished (later phases).</summary>
    public bool IsActive => true;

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
        };
        contract.MarkCreated(nowUtc);
        contract.AddDomainEvent(new ContractorHired(contract.Id, taskId, customerAccountId, contractorProfileId,
            contractorAccountId, price, scheduledDateUtc)
        { OccurredOnUtc = nowUtc });
        return contract;
    }
}

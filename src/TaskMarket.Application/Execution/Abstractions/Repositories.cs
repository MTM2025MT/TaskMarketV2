using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Execution.Abstractions;

public interface IJobContractRepository
{
    Task<JobContract?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The contract created from the accepted DirectOffer or Bid, if any (HireContractor idempotency).</summary>
    Task<JobContract?> GetBySourceIdAsync(Guid sourceId, CancellationToken cancellationToken);

    Task<bool> HasActiveForTaskAsync(Guid taskId, CancellationToken cancellationToken);

    /// <summary>D-125: the contractor's contracts that are Funded, for the suspension sweep.</summary>
    Task<IReadOnlyList<JobContract>> GetFundedOfContractorAsync(Guid contractorProfileId, CancellationToken cancellationToken);

    void Add(JobContract contract);
}

public interface IReviewRepository
{
    /// <summary>One review per side per contract (D-102; also a unique index).</summary>
    Task<bool> ExistsAsync(Guid jobContractId, ReviewSide side, CancellationToken cancellationToken);

    void Add(Review review);
}

public interface IDisputeTicketRepository
{
    Task<DisputeTicket?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>One dispute per contract ever (owner rule 4; also a unique index).</summary>
    Task<DisputeTicket?> GetByJobContractIdAsync(Guid jobContractId, CancellationToken cancellationToken);

    void Add(DisputeTicket ticket);
}

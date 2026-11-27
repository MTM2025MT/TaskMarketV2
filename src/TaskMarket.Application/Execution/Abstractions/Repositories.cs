using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Execution.Abstractions;

public interface IJobContractRepository
{
    Task<JobContract?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The contract created from the accepted DirectOffer or Bid, if any (HireContractor idempotency).</summary>
    Task<JobContract?> GetBySourceIdAsync(Guid sourceId, CancellationToken cancellationToken);

    Task<bool> HasActiveForTaskAsync(Guid taskId, CancellationToken cancellationToken);

    void Add(JobContract contract);
}

public interface IReviewRepository
{
    /// <summary>One review per side per contract (D-102; also a unique index).</summary>
    Task<bool> ExistsAsync(Guid jobContractId, ReviewSide side, CancellationToken cancellationToken);

    void Add(Review review);
}

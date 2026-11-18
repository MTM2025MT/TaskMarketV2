using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Application.Marketplace.Abstractions;

/// <summary>One repository per aggregate root.</summary>
public interface ITaskRepository
{
    Task<TaskItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    void Add(TaskItem task);
}

public interface IDirectOfferRepository
{
    Task<DirectOffer?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    void Add(DirectOffer offer);
}

public interface IBidRepository
{
    Task<Bid?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>All bids on the task (for RejectOtherBids).</summary>
    Task<IReadOnlyList<Bid>> GetByTaskAsync(Guid taskId, CancellationToken cancellationToken);

    /// <summary>D-038: does the contractor already have a non-terminal bid on the task?</summary>
    Task<bool> HasOpenBidAsync(Guid taskId, Guid contractorProfileId, CancellationToken cancellationToken);

    /// <summary>The accepted bid of a bidding round, if any (for CloseBidding).</summary>
    Task<Guid?> GetAcceptedBidIdAsync(Guid taskId, int biddingRound, CancellationToken cancellationToken);

    void Add(Bid bid);
}

/// <summary>Service categories are seeded reference data (D-039).</summary>
public interface IServiceCategoryLookup
{
    Task<bool> AllExistAsync(IReadOnlyCollection<int> categoryIds, CancellationToken cancellationToken);
}

/// <summary>Read used by the System before MatchContractors (spec section 11).</summary>
public interface IContractorMatcher
{
    /// <summary>Active, non-suspended contractors with the category as a skill in the same city (spec section 15).</summary>
    Task<IReadOnlyList<Guid>> FindAvailableAsync(
        int categoryId, string city, Guid excludeAccountId, CancellationToken cancellationToken);
}

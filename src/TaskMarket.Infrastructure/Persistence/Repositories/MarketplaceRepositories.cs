using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Communication.Abstractions;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Communication;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Identity;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Infrastructure.Persistence.Repositories;

internal sealed class TaskRepository(AppDbContext dbContext) : ITaskRepository
{
    public Task<TaskItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.Tasks.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public void Add(TaskItem task) => dbContext.Tasks.Add(task);
}

internal sealed class DirectOfferRepository(AppDbContext dbContext) : IDirectOfferRepository
{
    public Task<DirectOffer?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.DirectOffers.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public void Add(DirectOffer offer) => dbContext.DirectOffers.Add(offer);
}

internal sealed class BidRepository(AppDbContext dbContext) : IBidRepository
{
    private static readonly BidStatus[] OpenStatuses = [BidStatus.Submitted, BidStatus.Countered];

    public Task<Bid?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.Bids.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Bid>> GetByTaskAsync(Guid taskId, CancellationToken cancellationToken) =>
        await dbContext.Bids.Where(x => x.TaskId == taskId).ToListAsync(cancellationToken);

    public Task<bool> HasOpenBidAsync(Guid taskId, Guid contractorProfileId, CancellationToken cancellationToken) =>
        dbContext.Bids.AnyAsync(
            x => x.TaskId == taskId && x.ContractorProfileId == contractorProfileId && OpenStatuses.Contains(x.Status),
            cancellationToken);

    public Task<Guid?> GetAcceptedBidIdAsync(Guid taskId, int biddingRound, CancellationToken cancellationToken) =>
        dbContext.Bids
            .Where(x => x.TaskId == taskId && x.BiddingRound == biddingRound && x.Status == BidStatus.Accepted)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public void Add(Bid bid) => dbContext.Bids.Add(bid);
}

internal sealed class JobContractRepository(AppDbContext dbContext) : IJobContractRepository
{
    public Task<JobContract?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.JobContracts.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<JobContract?> GetBySourceIdAsync(Guid sourceId, CancellationToken cancellationToken) =>
        dbContext.JobContracts.FirstOrDefaultAsync(x => x.SourceId == sourceId, cancellationToken);

    // Must match JobContract.IsActive.
    public Task<bool> HasActiveForTaskAsync(Guid taskId, CancellationToken cancellationToken) =>
        dbContext.JobContracts.AnyAsync(
            x => x.TaskId == taskId && !JobContract.EndedStatuses.Contains(x.Status), cancellationToken);

    public async Task<IReadOnlyList<JobContract>> GetFundedOfContractorAsync(Guid contractorProfileId, CancellationToken cancellationToken) =>
        await dbContext.JobContracts
            .Where(x => x.ContractorProfileId == contractorProfileId && x.Status == JobContractStatus.Funded)
            .ToListAsync(cancellationToken);

    public void Add(JobContract contract) => dbContext.JobContracts.Add(contract);
}

internal sealed class DisputeTicketRepository(AppDbContext dbContext) : IDisputeTicketRepository
{
    public Task<DisputeTicket?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.DisputeTickets.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<DisputeTicket?> GetByJobContractIdAsync(Guid jobContractId, CancellationToken cancellationToken) =>
        dbContext.DisputeTickets.FirstOrDefaultAsync(x => x.JobContractId == jobContractId, cancellationToken);

    public void Add(DisputeTicket ticket) => dbContext.DisputeTickets.Add(ticket);
}

internal sealed class ReviewRepository(AppDbContext dbContext) : IReviewRepository
{
    public Task<bool> ExistsAsync(Guid jobContractId, ReviewSide side, CancellationToken cancellationToken) =>
        dbContext.Reviews.AnyAsync(x => x.JobContractId == jobContractId && x.Side == side, cancellationToken);

    public void Add(Review review) => dbContext.Reviews.Add(review);
}

internal sealed class ChatChannelRepository(AppDbContext dbContext) : IChatChannelRepository
{
    public Task<ChatChannel?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.ChatChannels.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<ChatChannel?> GetWithMessageAsync(Guid id, Guid messageId, CancellationToken cancellationToken) =>
        dbContext.ChatChannels
            .Include(x => x.Messages.Where(m => m.Id == messageId))
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<ChatChannel?> FindAsync(
        Guid taskId, Guid customerAccountId, Guid contractorProfileId, CancellationToken cancellationToken) =>
        dbContext.ChatChannels.FirstOrDefaultAsync(
            x => x.TaskId == taskId && x.CustomerAccountId == customerAccountId && x.ContractorProfileId == contractorProfileId,
            cancellationToken);

    public void Add(ChatChannel channel) => dbContext.ChatChannels.Add(channel);
}

internal sealed class ServiceCategoryLookup(AppDbContext dbContext) : IServiceCategoryLookup
{
    public async Task<bool> AllExistAsync(IReadOnlyCollection<int> categoryIds, CancellationToken cancellationToken)
    {
        var distinct = categoryIds.Distinct().ToList();
        var found = await dbContext.ServiceCategories.CountAsync(c => distinct.Contains(c.Id), cancellationToken);
        return found == distinct.Count;
    }
}

/// <summary>Matching = same category + same city, active and not suspended contractors (spec section 15).</summary>
internal sealed class ContractorMatcher(AppDbContext dbContext) : IContractorMatcher
{
    public async Task<IReadOnlyList<Guid>> FindAvailableAsync(
        int categoryId, string city, Guid excludeAccountId, CancellationToken cancellationToken) =>
        await dbContext.ContractorProfiles.AsNoTracking()
            .Where(p => p.Status == ContractorProfileStatus.Active && !p.IsSuspended
                && p.City == city
                && p.Skills.Any(s => s.CategoryId == categoryId)
                && p.UserAccountId != excludeAccountId)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);
}

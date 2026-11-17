using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Marketplace.Queries;
using TaskMarket.Domain.Identity;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

internal sealed class MarketplaceReadService(AppDbContext dbContext) : IMarketplaceReadService
{
    public async Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken) =>
        await dbContext.ServiceCategories.AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.Name))
            .ToListAsync(cancellationToken);

    public async Task<TaskDto?> GetTaskAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var rows = await TaskRows(dbContext.Tasks.AsNoTracking().Where(t => t.Id == taskId)).ToListAsync(cancellationToken);
        return rows.Select(ToDto).FirstOrDefault();
    }

    public async Task<bool> IsContractorOnTaskAsync(Guid taskId, Guid accountId, CancellationToken cancellationToken) =>
        await dbContext.DirectOffers.AnyAsync(o => o.TaskId == taskId && o.ContractorAccountId == accountId, cancellationToken)
        || await dbContext.Bids.AnyAsync(b => b.TaskId == taskId && b.ContractorAccountId == accountId, cancellationToken)
        || await dbContext.JobContracts.AnyAsync(c => c.TaskId == taskId && c.ContractorAccountId == accountId, cancellationToken);

    public Task<PagedResult<TaskDto>> GetTasksOfCustomerAsync(
        Guid customerAccountId, int page, int pageSize, CancellationToken cancellationToken) =>
        PageTasks(
            dbContext.Tasks.AsNoTracking().Where(t => t.CustomerAccountId == customerAccountId),
            q => q.OrderByDescending(t => t.CreatedAtUtc),
            page, pageSize, cancellationToken);

    public Task<PagedResult<TaskDto>> GetOpenTasksAsync(
        int? categoryId, string? city, Guid excludeCustomerAccountId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = dbContext.Tasks.AsNoTracking()
            .Where(t => t.Status == TaskItemStatus.Published && t.CustomerAccountId != excludeCustomerAccountId);
        if (categoryId is not null)
        {
            query = query.Where(t => t.CategoryId == categoryId);
        }

        if (!string.IsNullOrWhiteSpace(city))
        {
            var trimmed = city.Trim();
            query = query.Where(t => t.City == trimmed); // case-insensitive with the default SQL Server collation
        }

        return PageTasks(query, q => q.OrderBy(t => t.BiddingEndsAtUtc), page, pageSize, cancellationToken);
    }

    public async Task<PagedResult<NegotiationDto>> GetNegotiationsOnTaskAsync(
        Guid taskId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var offers = await OfferDtos(dbContext.DirectOffers.Where(o => o.TaskId == taskId), cancellationToken);
        var bids = await BidDtos(dbContext.Bids.Where(b => b.TaskId == taskId), cancellationToken);
        var all = offers.Concat(bids).OrderByDescending(n => n.UpdatedAtUtc).ToList();
        return new PagedResult<NegotiationDto>(
            all.Skip((page - 1) * pageSize).Take(pageSize).ToList(), page, pageSize, all.Count);
    }

    public async Task<PagedResult<NegotiationDto>> GetDirectOffersOfContractorAsync(
        Guid contractorAccountId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = dbContext.DirectOffers.Where(o => o.ContractorAccountId == contractorAccountId);
        var total = await query.CountAsync(cancellationToken);
        var items = await OfferDtos(
            query.OrderByDescending(o => o.UpdatedAtUtc).Skip((page - 1) * pageSize).Take(pageSize), cancellationToken);
        return new PagedResult<NegotiationDto>(items, page, pageSize, total);
    }

    public async Task<PagedResult<NegotiationDto>> GetBidsOfContractorAsync(
        Guid contractorAccountId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = dbContext.Bids.Where(b => b.ContractorAccountId == contractorAccountId);
        var total = await query.CountAsync(cancellationToken);
        var items = await BidDtos(
            query.OrderByDescending(b => b.UpdatedAtUtc).Skip((page - 1) * pageSize).Take(pageSize), cancellationToken);
        return new PagedResult<NegotiationDto>(items, page, pageSize, total);
    }

    public async Task<PagedResult<ContractorSummaryDto>> GetAvailableContractorsAsync(
        int? categoryId, string? city, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = dbContext.ContractorProfiles.AsNoTracking()
            .Where(p => p.Status == ContractorProfileStatus.Active && !p.IsSuspended);
        if (categoryId is not null)
        {
            query = query.Where(p => p.CategoryIds.Contains(categoryId.Value));
        }

        if (!string.IsNullOrWhiteSpace(city))
        {
            var trimmed = city.Trim();
            query = query.Where(p => p.City == trimmed);
        }

        var total = await query.CountAsync(cancellationToken);
        var profiles = await query.OrderBy(p => p.DisplayName).Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);

        // Rating comes with reviews in Phase 3 (D-048).
        var items = profiles.ConvertAll(p =>
            new ContractorSummaryDto(p.Id, p.DisplayName, p.City, p.CategoryIds.ToList(), Rating: null, ReviewCount: 0));
        return new PagedResult<ContractorSummaryDto>(items, page, pageSize, total);
    }

    public async Task<ContractorPublicProfileDto?> GetContractorPublicProfileAsync(
        Guid contractorProfileId, CancellationToken cancellationToken)
    {
        var p = await dbContext.ContractorProfiles.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == contractorProfileId, cancellationToken);

        // Rating and past jobs come with work completion and reviews in Phase 3 (D-048).
        return p is null
            ? null
            : new ContractorPublicProfileDto(p.Id, p.DisplayName, p.Bio, p.City, p.CategoryIds.ToList(),
                p.IsAvailableForMatching, Rating: null, ReviewCount: 0, PastJobs: []);
    }

    private async Task<PagedResult<TaskDto>> PageTasks(
        IQueryable<TaskItem> filtered,
        Func<IQueryable<TaskItem>, IOrderedQueryable<TaskItem>> order,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var total = await filtered.CountAsync(cancellationToken);
        var rows = await TaskRows(order(filtered).Skip((page - 1) * pageSize).Take(pageSize)).ToListAsync(cancellationToken);
        return new PagedResult<TaskDto>(rows.ConvertAll(ToDto), page, pageSize, total);
    }

    private IQueryable<TaskRow> TaskRows(IQueryable<TaskItem> tasks) =>
        from t in tasks
        join c in dbContext.ServiceCategories.AsNoTracking() on t.CategoryId equals c.Id into categories
        from c in categories.DefaultIfEmpty()
        select new TaskRow(t, c == null ? null : c.Name);

    private static TaskDto ToDto(TaskRow row)
    {
        var t = row.Task;
        return new TaskDto(t.Id, t.CustomerAccountId, t.Title, t.Description, t.CategoryId, row.CategoryName, t.City,
            t.ScheduledDateUtc, t.PhotoUrls.ToList(), t.Status.ToString(), t.BiddingRound, t.BiddingEndsAtUtc, t.CreatedAtUtc,
            t.JobContractId);
    }

    private async Task<List<NegotiationDto>> OfferDtos(IQueryable<DirectOffer> offers, CancellationToken cancellationToken)
    {
        var rows = await (
            from o in offers.AsNoTracking()
            join t in dbContext.Tasks.AsNoTracking() on o.TaskId equals t.Id
            join p in dbContext.ContractorProfiles.AsNoTracking() on o.ContractorProfileId equals p.Id
            select new { Offer = o, t.Title, p.DisplayName }).ToListAsync(cancellationToken);

        return rows.ConvertAll(r => ToDto(r.Offer, "DirectOffer", r.Offer.Status.ToString(), null, r.Title, r.DisplayName));
    }

    private async Task<List<NegotiationDto>> BidDtos(IQueryable<Bid> bids, CancellationToken cancellationToken)
    {
        var rows = await (
            from b in bids.AsNoTracking()
            join t in dbContext.Tasks.AsNoTracking() on b.TaskId equals t.Id
            join p in dbContext.ContractorProfiles.AsNoTracking() on b.ContractorProfileId equals p.Id
            select new { Bid = b, t.Title, p.DisplayName }).ToListAsync(cancellationToken);

        return rows.ConvertAll(r => ToDto(r.Bid, "Bid", r.Bid.Status.ToString(), r.Bid.BiddingRound, r.Title, r.DisplayName));
    }

    private static NegotiationDto ToDto(
        Negotiation n, string kind, string status, int? biddingRound, string taskTitle, string contractorName) =>
        new(n.Id, kind, n.TaskId, taskTitle, status, n.CustomerAccountId, n.ContractorProfileId, contractorName, n.Price,
            n.ProposedDateUtc, n.LastOfferBy.ToString(), biddingRound, n.CreatedAtUtc, n.UpdatedAtUtc,
            n.Rounds.OrderBy(r => r.Number)
                .Select(r => new NegotiationRoundDto(r.Number, r.Side.ToString(), r.Price, r.ProposedDateUtc, r.SentAtUtc, r.IsRejected))
                .ToList());

    private sealed record TaskRow(TaskItem Task, string? CategoryName);
}

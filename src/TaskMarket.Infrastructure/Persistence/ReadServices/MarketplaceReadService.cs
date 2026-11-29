using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Marketplace.Queries;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Identity;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

internal sealed class MarketplaceReadService(AppDbContext dbContext) : IMarketplaceReadService
{
    /// <summary>The public profile lists at most this many past jobs (newest first).</summary>
    private const int MaxPastJobs = 20;

    public async Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken) =>
        await dbContext.ServiceCategories.AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.Name))
            .ToListAsync(cancellationToken);

    public async Task<TaskDto?> GetTaskAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var rows = await TaskRows(dbContext.Tasks.AsNoTracking().Where(t => t.Id == taskId)).ToListAsync(cancellationToken);
        return rows.Select(r => ToDto(r, includePrivate: true)).FirstOrDefault();
    }

    // An ended contract no longer counts: that contractor loses the address and phone (D-075, D-117).
    public Task<Guid?> GetHiredContractorAccountIdAsync(Guid taskId, CancellationToken cancellationToken) =>
        dbContext.JobContracts.AsNoTracking()
            .Where(c => c.TaskId == taskId && !JobContract.EndedStatuses.Contains(c.Status))
            .OrderByDescending(c => c.CreatedAtUtc)
            .Select(c => (Guid?)c.ContractorAccountId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> IsContractorOnTaskAsync(Guid taskId, Guid accountId, CancellationToken cancellationToken) =>
        await dbContext.DirectOffers.AnyAsync(o => o.TaskId == taskId && o.ContractorAccountId == accountId, cancellationToken)
        || await dbContext.Bids.AnyAsync(b => b.TaskId == taskId && b.ContractorAccountId == accountId, cancellationToken)
        || await dbContext.JobContracts.AnyAsync(c => c.TaskId == taskId && c.ContractorAccountId == accountId, cancellationToken);

    public Task<PagedResult<TaskDto>> GetTasksOfCustomerAsync(
        Guid customerAccountId, int page, int pageSize, CancellationToken cancellationToken) =>
        PageTasks(
            dbContext.Tasks.AsNoTracking().Where(t => t.CustomerAccountId == customerAccountId),
            includePrivate: true,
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

        return PageTasks(query, includePrivate: false, page, pageSize, cancellationToken); // D-055: city only
    }

    public async Task<PagedResult<NegotiationDto>> GetNegotiationsOnTaskAsync(
        Guid taskId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var offers = await OfferDtos(dbContext.DirectOffers.Where(o => o.TaskId == taskId), cancellationToken);
        var bids = await BidDtos(dbContext.Bids.Where(b => b.TaskId == taskId), cancellationToken);
        var all = offers.Concat(bids).OrderByDescending(n => n.CreatedAtUtc).ThenBy(n => n.Id).ToList();
        return new PagedResult<NegotiationDto>(
            all.Skip((page - 1) * pageSize).Take(pageSize).ToList(), page, pageSize, all.Count);
    }

    public async Task<PagedResult<NegotiationDto>> GetDirectOffersOfContractorAsync(
        Guid contractorAccountId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = dbContext.DirectOffers.Where(o => o.ContractorAccountId == contractorAccountId);
        var total = await query.CountAsync(cancellationToken);
        var items = await OfferDtos(
            query.OrderByDescending(o => o.CreatedAtUtc).ThenBy(o => o.Id).Skip((page - 1) * pageSize).Take(pageSize),
            cancellationToken);
        return new PagedResult<NegotiationDto>(items, page, pageSize, total);
    }

    public async Task<PagedResult<NegotiationDto>> GetBidsOfContractorAsync(
        Guid contractorAccountId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = dbContext.Bids.Where(b => b.ContractorAccountId == contractorAccountId);
        var total = await query.CountAsync(cancellationToken);
        var items = await BidDtos(
            query.OrderByDescending(b => b.CreatedAtUtc).ThenBy(b => b.Id).Skip((page - 1) * pageSize).Take(pageSize),
            cancellationToken);
        return new PagedResult<NegotiationDto>(items, page, pageSize, total);
    }

    public async Task<PagedResult<ContractorSummaryDto>> GetAvailableContractorsAsync(
        int? categoryId, string? city, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = dbContext.ContractorProfiles.AsNoTracking()
            .Where(p => p.Status == ContractorProfileStatus.Active && !p.IsSuspended);
        if (categoryId is not null)
        {
            query = query.Where(p => p.Skills.Any(s => s.CategoryId == categoryId.Value));
        }

        if (!string.IsNullOrWhiteSpace(city))
        {
            var trimmed = city.Trim();
            query = query.Where(p => p.City == trimmed);
        }

        var total = await query.CountAsync(cancellationToken);
        var profiles = await query.OrderByDescending(p => p.CreatedAtUtc).ThenBy(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);

        var ratings = await RatingsAsync(profiles.ConvertAll(p => p.Id), cancellationToken);
        var items = profiles.ConvertAll(p =>
        {
            var (rating, count) = ratings.GetValueOrDefault(p.Id);
            return new ContractorSummaryDto(p.Id, p.DisplayName, p.City, p.CategoryIds.ToList(), rating, count);
        });
        return new PagedResult<ContractorSummaryDto>(items, page, pageSize, total);
    }

    public async Task<ContractorPublicProfileDto?> GetContractorPublicProfileAsync(
        Guid contractorProfileId, CancellationToken cancellationToken)
    {
        var p = await dbContext.ContractorProfiles.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == contractorProfileId, cancellationToken);

        if (p is null)
        {
            return null;
        }

        var (rating, count) = (await RatingsAsync([p.Id], cancellationToken)).GetValueOrDefault(p.Id);

        // Past jobs = the contractor's approved contracts, newest first (D-103).
        var pastJobs = await (
                from c in dbContext.JobContracts.AsNoTracking()
                where c.ContractorProfileId == p.Id && c.Status == JobContractStatus.WorkApproved
                join t in dbContext.Tasks.AsNoTracking() on c.TaskId equals t.Id
                orderby c.ApprovedAtUtc descending, c.Id
                select new PastJobDto(t.Id, t.Title, c.ApprovedAtUtc!.Value))
            .Take(MaxPastJobs)
            .ToListAsync(cancellationToken);

        return new ContractorPublicProfileDto(p.Id, p.DisplayName, p.Bio, p.City, p.CategoryIds.ToList(),
            p.IsAvailableForMatching, rating, count, pastJobs);
    }

    /// <summary>
    /// D-103: the average of the customers' ratings of each contractor (2 decimals) and the number of reviews, computed from
    /// the Reviews table so nothing has to be kept in sync. No reviews: rating null, count 0.
    /// </summary>
    private async Task<Dictionary<Guid, (decimal? Rating, int Count)>> RatingsAsync(
        List<Guid> contractorProfileIds, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Reviews.AsNoTracking()
            .Where(r => r.Side == ReviewSide.CustomerReviewsContractor && contractorProfileIds.Contains(r.ContractorProfileId))
            .GroupBy(r => r.ContractorProfileId)
            .Select(g => new { ContractorProfileId = g.Key, Sum = g.Sum(r => r.Rating), Count = g.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(
            r => r.ContractorProfileId,
            r => ((decimal?)Math.Round((decimal)r.Sum / r.Count, 2, MidpointRounding.AwayFromZero), r.Count));
    }

    /// <summary>Lists are sorted newest first (D-058).</summary>
    private async Task<PagedResult<TaskDto>> PageTasks(
        IQueryable<TaskItem> filtered,
        bool includePrivate,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var total = await filtered.CountAsync(cancellationToken);
        var paged = filtered.OrderByDescending(t => t.CreatedAtUtc).ThenBy(t => t.Id).Skip((page - 1) * pageSize).Take(pageSize);
        var rows = await TaskRows(paged).ToListAsync(cancellationToken);
        var items = rows
            .OrderByDescending(r => r.Task.CreatedAtUtc).ThenBy(r => r.Task.Id)
            .Select(r => ToDto(r, includePrivate))
            .ToList();
        return new PagedResult<TaskDto>(items, page, pageSize, total);
    }

    private IQueryable<TaskRow> TaskRows(IQueryable<TaskItem> tasks) =>
        from t in tasks
        join u in dbContext.UserAccounts.AsNoTracking() on t.CustomerAccountId equals u.Id
        join c in dbContext.ServiceCategories.AsNoTracking() on t.CategoryId equals c.Id into categories
        from c in categories.DefaultIfEmpty()
        select new TaskRow(t, c == null ? null : c.Name, u.FirstName, u.LastName, u.PhoneNumber);

    private static TaskDto ToDto(TaskRow row, bool includePrivate)
    {
        var t = row.Task;
        var privateDetails = includePrivate
            ? new TaskPrivateDetailsDto(t.Street, t.Building, t.AddressDetails, row.CustomerFirstName, row.CustomerLastName,
                row.CustomerPhoneNumber)
            : null;
        return new TaskDto(t.Id, t.CustomerAccountId, t.Title, t.Description, t.CategoryId, row.CategoryName, t.City,
            t.ScheduledDateUtc, t.Budget, t.PhotoUrls.ToList(), t.Status.ToString(), t.BiddingRound, t.BiddingEndsAtUtc,
            t.JobContractId, t.CancelledAtUtc, t.CreatedAtUtc, t.UpdatedAtUtc, privateDetails);
    }

    private async Task<List<NegotiationDto>> OfferDtos(IQueryable<DirectOffer> offers, CancellationToken cancellationToken)
    {
        var rows = await (
            from o in offers.AsNoTracking()
            join t in dbContext.Tasks.AsNoTracking() on o.TaskId equals t.Id
            join p in dbContext.ContractorProfiles.AsNoTracking() on o.ContractorProfileId equals p.Id
            join u in dbContext.UserAccounts.AsNoTracking() on o.CustomerAccountId equals u.Id
            select new { Offer = o, t.Title, p.DisplayName, u.FirstName, u.LastName }).ToListAsync(cancellationToken);

        return rows
            .OrderByDescending(r => r.Offer.CreatedAtUtc).ThenBy(r => r.Offer.Id)
            .Select(r => ToDto(r.Offer, "DirectOffer", r.Offer.Status.ToString(), null, r.Title, r.DisplayName, r.FirstName, r.LastName))
            .ToList();
    }

    private async Task<List<NegotiationDto>> BidDtos(IQueryable<Bid> bids, CancellationToken cancellationToken)
    {
        var rows = await (
            from b in bids.AsNoTracking()
            join t in dbContext.Tasks.AsNoTracking() on b.TaskId equals t.Id
            join p in dbContext.ContractorProfiles.AsNoTracking() on b.ContractorProfileId equals p.Id
            join u in dbContext.UserAccounts.AsNoTracking() on b.CustomerAccountId equals u.Id
            select new { Bid = b, t.Title, p.DisplayName, u.FirstName, u.LastName }).ToListAsync(cancellationToken);

        return rows
            .OrderByDescending(r => r.Bid.CreatedAtUtc).ThenBy(r => r.Bid.Id)
            .Select(r => ToDto(r.Bid, "Bid", r.Bid.Status.ToString(), r.Bid.BiddingRound, r.Title, r.DisplayName, r.FirstName, r.LastName))
            .ToList();
    }

    private static NegotiationDto ToDto(
        Negotiation n,
        string kind,
        string status,
        int? biddingRound,
        string taskTitle,
        string contractorName,
        string customerFirstName,
        string customerLastName) =>
        new(n.Id, kind, n.TaskId, taskTitle, status, n.CustomerAccountId, customerFirstName, customerLastName,
            n.ContractorProfileId, contractorName, n.Price, n.ProposedDateUtc, n.Note, n.LastOfferBy.ToString(), biddingRound,
            n.CreatedAtUtc, n.UpdatedAtUtc,
            n.Rounds.OrderBy(r => r.Number)
                .Select(r => new NegotiationRoundDto(
                    r.Number, r.Side.ToString(), r.Price, r.ProposedDateUtc, r.Note, r.SentAtUtc, r.IsRejected))
                .ToList());

    private sealed record TaskRow(
        TaskItem Task, string? CategoryName, string CustomerFirstName, string CustomerLastName, string? CustomerPhoneNumber);
}

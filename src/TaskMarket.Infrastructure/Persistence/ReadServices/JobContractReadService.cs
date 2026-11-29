using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Execution.Queries;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

internal sealed class JobContractReadService(AppDbContext dbContext) : IJobContractReadService
{
    public async Task<JobContractDto?> GetAsync(Guid jobContractId, CancellationToken cancellationToken)
    {
        var rows = await Rows(dbContext.JobContracts.AsNoTracking().Where(c => c.Id == jobContractId))
            .ToListAsync(cancellationToken);
        var reviews = await ReviewsAsync(rows, cancellationToken);
        return rows.Select(r => ToDto(r, reviews)).FirstOrDefault();
    }

    public async Task<PagedResult<JobContractDto>> GetForAccountAsync(
        Guid accountId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var filtered = dbContext.JobContracts.AsNoTracking()
            .Where(c => c.CustomerAccountId == accountId || c.ContractorAccountId == accountId);
        var total = await filtered.CountAsync(cancellationToken);
        var paged = filtered.OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id).Skip((page - 1) * pageSize).Take(pageSize);
        var rows = await Rows(paged).ToListAsync(cancellationToken);
        var reviews = await ReviewsAsync(rows, cancellationToken);
        var items = rows
            .OrderByDescending(r => r.Contract.CreatedAtUtc).ThenBy(r => r.Contract.Id)
            .Select(r => ToDto(r, reviews))
            .ToList();
        return new PagedResult<JobContractDto>(items, page, pageSize, total);
    }

    private IQueryable<ContractRow> Rows(IQueryable<JobContract> contracts) =>
        from c in contracts
        join t in dbContext.Tasks.AsNoTracking() on c.TaskId equals t.Id
        join e in dbContext.EscrowPayments.AsNoTracking() on c.Id equals e.JobContractId into payments
        from e in payments.DefaultIfEmpty()
        join p in dbContext.Payouts.AsNoTracking() on c.Id equals p.JobContractId into payouts
        from p in payouts.DefaultIfEmpty()
        join d in dbContext.DisputeTickets.AsNoTracking() on c.Id equals d.JobContractId into disputes
        from d in disputes.DefaultIfEmpty()
        select new ContractRow(c, t.Title, e, p, d == null ? null : (Guid?)d.Id);

    private async Task<ILookup<Guid, ReviewDto>> ReviewsAsync(List<ContractRow> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(r => r.Contract.Id).ToList();
        var reviews = await dbContext.Reviews.AsNoTracking()
            .Where(r => ids.Contains(r.JobContractId))
            .OrderBy(r => r.CreatedAtUtc)
            .ToListAsync(cancellationToken);
        return reviews.ToLookup(
            r => r.JobContractId, r => new ReviewDto(r.Id, r.Side.ToString(), r.Rating, r.Comment, r.CreatedAtUtc));
    }

    private static JobContractDto ToDto(ContractRow row, ILookup<Guid, ReviewDto> reviews)
    {
        var c = row.Contract;
        var e = row.Payment;
        var p = row.Payout;
        var escrow = e is null
            ? null
            : new EscrowStateDto(e.Status.ToString(), e.Amount, e.AuthorizationAttempt, e.LastFailureCode, e.AuthorizedAtUtc,
                e.FundedAtUtc, e.ReleasedAtUtc, e.RefundAmount, e.ContractorShareAmount, e.RefundedAtUtc);
        var payout = p is null
            ? null
            : new PayoutStateDto(p.Status.ToString(), p.GrossAmount, p.PlatformFeePercent, p.PlatformFee, p.NetAmount, p.Attempt,
                p.PaidOutAtUtc, p.FineDeducted);
        return new JobContractDto(c.Id, c.TaskId, row.TaskTitle, c.CustomerAccountId, c.ContractorProfileId, c.ContractorAccountId,
            c.Price, c.ScheduledDateUtc, c.Status.ToString(), c.HiredAtUtc, c.PaymentDueAtUtc, c.HireCancelledAtUtc,
            c.FundedAtUtc, c.CreatedAtUtc, c.UpdatedAtUtc, escrow, c.WorkStartedAtUtc, c.WorkCompletedAtUtc, c.AutoApproveAtUtc,
            c.RevisionCount, c.ApprovedAtUtc, c.ApprovedAutomatically, payout, reviews[c.Id].ToList(), c.CancelledAtUtc,
            c.NoShowAtUtc, c.RejectedAtUtc, c.DisputeWindowEndsAtUtc, row.DisputeTicketId, c.DisputeOutcome?.ToString());
    }

    private sealed record ContractRow(JobContract Contract, string TaskTitle, EscrowPayment? Payment, Payout? Payout, Guid? DisputeTicketId);
}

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
        return rows.Select(ToDto).FirstOrDefault();
    }

    public async Task<PagedResult<JobContractDto>> GetForAccountAsync(
        Guid accountId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var filtered = dbContext.JobContracts.AsNoTracking()
            .Where(c => c.CustomerAccountId == accountId || c.ContractorAccountId == accountId);
        var total = await filtered.CountAsync(cancellationToken);
        var paged = filtered.OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id).Skip((page - 1) * pageSize).Take(pageSize);
        var rows = await Rows(paged).ToListAsync(cancellationToken);
        var items = rows
            .OrderByDescending(r => r.Contract.CreatedAtUtc).ThenBy(r => r.Contract.Id)
            .Select(ToDto)
            .ToList();
        return new PagedResult<JobContractDto>(items, page, pageSize, total);
    }

    private IQueryable<ContractRow> Rows(IQueryable<JobContract> contracts) =>
        from c in contracts
        join t in dbContext.Tasks.AsNoTracking() on c.TaskId equals t.Id
        join e in dbContext.EscrowPayments.AsNoTracking() on c.Id equals e.JobContractId into payments
        from e in payments.DefaultIfEmpty()
        select new ContractRow(c, t.Title, e);

    private static JobContractDto ToDto(ContractRow row)
    {
        var c = row.Contract;
        var e = row.Payment;
        var escrow = e is null
            ? null
            : new EscrowStateDto(e.Status.ToString(), e.Amount, e.AuthorizationAttempt, e.LastFailureCode, e.AuthorizedAtUtc, e.FundedAtUtc);
        return new JobContractDto(c.Id, c.TaskId, row.TaskTitle, c.CustomerAccountId, c.ContractorProfileId, c.ContractorAccountId,
            c.Price, c.ScheduledDateUtc, c.Status.ToString(), c.HiredAtUtc, c.PaymentDueAtUtc, c.HireCancelledAtUtc,
            c.FundedAtUtc, c.CreatedAtUtc, c.UpdatedAtUtc, escrow);
    }

    private sealed record ContractRow(JobContract Contract, string TaskTitle, EscrowPayment? Payment);
}

using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Execution.Queries;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

internal sealed class DisputeReadService(AppDbContext dbContext) : IDisputeReadService
{
    public async Task<DisputeDto?> GetAsync(Guid disputeTicketId, CancellationToken cancellationToken)
    {
        var ticket = await dbContext.DisputeTickets.AsNoTracking().FirstOrDefaultAsync(d => d.Id == disputeTicketId, cancellationToken);
        return ticket is null ? null : (await ToDtosAsync([ticket], cancellationToken)).Single();
    }

    public async Task<PagedResult<DisputeDto>> GetPageAsync(
        DisputeStatus? status, int page, int pageSize, CancellationToken cancellationToken)
    {
        var filtered = dbContext.DisputeTickets.AsNoTracking().Where(d => status == null || d.Status == status);
        var total = await filtered.CountAsync(cancellationToken);
        var tickets = await filtered.OrderByDescending(d => d.CreatedAtUtc).ThenBy(d => d.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new PagedResult<DisputeDto>(await ToDtosAsync(tickets, cancellationToken), page, pageSize, total);
    }

    private async Task<List<DisputeDto>> ToDtosAsync(List<DisputeTicket> tickets, CancellationToken cancellationToken)
    {
        var contractIds = tickets.Select(t => t.JobContractId).ToList();
        var contracts = await (
            from c in dbContext.JobContracts.AsNoTracking()
            where contractIds.Contains(c.Id)
            join t in dbContext.Tasks.AsNoTracking() on c.TaskId equals t.Id
            join e in dbContext.EscrowPayments.AsNoTracking() on c.Id equals e.JobContractId into escrows
            from e in escrows.DefaultIfEmpty()
            join ch in dbContext.ChatChannels.AsNoTracking()
                on new { c.TaskId, c.CustomerAccountId, c.ContractorProfileId }
                equals new { ch.TaskId, ch.CustomerAccountId, ch.ContractorProfileId } into channels
            from ch in channels.DefaultIfEmpty()
            select new
            {
                c.Id,
                c.Price,
                c.Status,
                TaskTitle = t.Title,
                EscrowStatus = e == null ? null : (Domain.Finance.EscrowPaymentStatus?)e.Status,
                ChannelId = ch == null ? null : (Guid?)ch.Id,
            }).ToListAsync(cancellationToken);
        var byId = contracts.ToDictionary(c => c.Id);

        return tickets.Select(d =>
        {
            var c = byId[d.JobContractId];
            return new DisputeDto(d.Id, d.JobContractId, d.TaskId, c.TaskTitle, d.CustomerAccountId, d.ContractorAccountId, c.Price,
                d.RaisedBy.ToString(), d.Status.ToString(), d.RaisedAtUtc, d.ContractorPercent, d.ResolutionNote, d.ResolvedAtUtc,
                c.Status.ToString(), c.EscrowStatus?.ToString(), c.ChannelId,
                d.Evidence.OrderBy(x => x.AddedAtUtc)
                    .Select(x => new DisputeEvidenceDto(x.Id, x.Side.ToString(), x.Text, x.Urls.ToList(), x.AddedAtUtc)).ToList());
        }).ToList();
    }
}

using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Communication.Queries;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

internal sealed class ChatReadService(AppDbContext dbContext) : IChatReadService
{
    public async Task<PagedResult<ChatChannelDto>> GetChannelsOfAccountAsync(
        Guid accountId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var channels = dbContext.ChatChannels.AsNoTracking()
            .Where(c => c.CustomerAccountId == accountId || c.ContractorAccountId == accountId);
        var total = await channels.CountAsync(cancellationToken);

        var items = await (
            from c in channels
            join t in dbContext.Tasks.AsNoTracking() on c.TaskId equals t.Id
            join p in dbContext.ContractorProfiles.AsNoTracking() on c.ContractorProfileId equals p.Id
            join u in dbContext.UserAccounts.AsNoTracking() on c.CustomerAccountId equals u.Id
            let lastMessageAt = dbContext.ChatMessages.Where(m => m.ChatChannelId == c.Id).Max(m => (DateTime?)m.SentAtUtc)
            orderby c.CreatedAtUtc descending, c.Id
            select new ChatChannelDto(
                c.Id,
                c.TaskId,
                t.Title,
                c.CustomerAccountId,
                u.FirstName,
                u.LastName,
                c.ContractorProfileId,
                c.ContractorAccountId,
                p.DisplayName,
                c.CreatedAtUtc,
                c.UpdatedAtUtc,
                lastMessageAt,
                dbContext.ChatMessages.Count(m => m.ChatChannelId == c.Id && m.SenderAccountId != accountId && m.ReadAtUtc == null)))
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<ChatChannelDto>(items, page, pageSize, total);
    }

    public async Task<(Guid CustomerAccountId, Guid ContractorAccountId)?> GetParticipantsAsync(
        Guid chatChannelId, CancellationToken cancellationToken)
    {
        var row = await dbContext.ChatChannels.AsNoTracking()
            .Where(c => c.Id == chatChannelId)
            .Select(c => new { c.CustomerAccountId, c.ContractorAccountId })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : (row.CustomerAccountId, row.ContractorAccountId);
    }

    public async Task<PagedResult<ChatMessageDto>> GetMessagesAsync(
        Guid chatChannelId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var messages = dbContext.ChatMessages.AsNoTracking().Where(m => m.ChatChannelId == chatChannelId);
        var total = await messages.CountAsync(cancellationToken);
        var items = await messages
            .OrderByDescending(m => m.SentAtUtc).ThenBy(m => m.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(m => new ChatMessageDto(m.Id, m.SenderAccountId, m.Text, m.SentAtUtc, m.ReadAtUtc))
            .ToListAsync(cancellationToken);
        return new PagedResult<ChatMessageDto>(items, page, pageSize, total);
    }
}

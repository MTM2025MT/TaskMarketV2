using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Communication.Queries;

public sealed record ChatChannelDto(
    Guid Id,
    Guid TaskId,
    string TaskTitle,
    Guid CustomerAccountId,
    string CustomerFirstName,
    string CustomerLastName,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    string ContractorDisplayName,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? LastMessageAtUtc,
    int UnreadCount);

public sealed record ChatMessageDto(Guid Id, Guid SenderAccountId, string Text, DateTime SentAtUtc, DateTime? ReadAtUtc);

public interface IChatReadService
{
    /// <summary>Channels where the account is the customer or the contractor; UnreadCount is for that account.</summary>
    Task<PagedResult<ChatChannelDto>> GetChannelsOfAccountAsync(Guid accountId, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>The two participants' account ids, or null if the channel does not exist.</summary>
    Task<(Guid CustomerAccountId, Guid ContractorAccountId)?> GetParticipantsAsync(Guid chatChannelId, CancellationToken cancellationToken);

    /// <summary>Newest first.</summary>
    Task<PagedResult<ChatMessageDto>> GetMessagesAsync(Guid chatChannelId, int page, int pageSize, CancellationToken cancellationToken);
}

/// <summary>The caller's chats.</summary>
public sealed record GetMyChats(Guid AccountId, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<ChatChannelDto>>>, IPagedQuery;

public sealed class GetMyChatsValidator : AbstractValidator<GetMyChats>
{
    public GetMyChatsValidator() => Include(new PagedQueryValidator());
}

public sealed class GetMyChatsHandler(IChatReadService readService)
    : IQueryHandler<GetMyChats, ErrorOr<PagedResult<ChatChannelDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<ChatChannelDto>>> Handle(GetMyChats query, CancellationToken cancellationToken) =>
        await readService.GetChannelsOfAccountAsync(query.AccountId, query.Page, query.PageSize, cancellationToken);
}

/// <summary>Read model "Chat messages" (Customer, Contractor). Participants only.</summary>
public sealed record GetChatMessages(Guid AccountId, Guid ChatChannelId, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<ChatMessageDto>>>, IPagedQuery;

public sealed class GetChatMessagesValidator : AbstractValidator<GetChatMessages>
{
    public GetChatMessagesValidator() => Include(new PagedQueryValidator());
}

public sealed class GetChatMessagesHandler(IChatReadService readService)
    : IQueryHandler<GetChatMessages, ErrorOr<PagedResult<ChatMessageDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<ChatMessageDto>>> Handle(GetChatMessages query, CancellationToken cancellationToken)
    {
        var participants = await readService.GetParticipantsAsync(query.ChatChannelId, cancellationToken);
        if (participants is null)
        {
            return DomainErrors.ChatChannel.NotFound;
        }

        if (participants.Value.CustomerAccountId != query.AccountId && participants.Value.ContractorAccountId != query.AccountId)
        {
            return DomainErrors.ChatChannel.NotParticipant;
        }

        return await readService.GetMessagesAsync(query.ChatChannelId, query.Page, query.PageSize, cancellationToken);
    }
}

using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Communication.Queries;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Execution.Queries;

public sealed record DisputeEvidenceDto(Guid Id, string Side, string Text, IReadOnlyList<string> Urls, DateTime AddedAtUtc);

/// <summary>
/// A dispute with its evidence (owner rule 4) and the state of its contract and escrow. Shown to both parties and to the Admin
/// (read model "Open disputes with evidence and chat", spec section 11); the Admin reads the chat with <see cref="GetDisputeChat"/>.
/// </summary>
public sealed record DisputeDto(
    Guid Id,
    Guid JobContractId,
    Guid TaskId,
    string TaskTitle,
    Guid CustomerAccountId,
    Guid ContractorAccountId,
    decimal Price,
    string RaisedBy,
    string Status,
    DateTime RaisedAtUtc,
    int? ContractorPercent,
    string? ResolutionNote,
    DateTime? ResolvedAtUtc,
    string ContractStatus,
    string? EscrowStatus,
    Guid? ChatChannelId,
    IReadOnlyList<DisputeEvidenceDto> Evidence);

public interface IDisputeReadService
{
    Task<DisputeDto?> GetAsync(Guid disputeTicketId, CancellationToken cancellationToken);

    /// <summary>Newest first; <paramref name="status"/> null = all.</summary>
    Task<PagedResult<DisputeDto>> GetPageAsync(DisputeStatus? status, int page, int pageSize, CancellationToken cancellationToken);
}

/// <summary>One dispute, for the customer or the contractor of its contract.</summary>
public sealed record GetDispute(Guid ActorAccountId, Guid DisputeTicketId) : IQuery<ErrorOr<DisputeDto>>;

/// <summary>Admin: disputes, by default the open ones (spec section 11).</summary>
public sealed record GetDisputesForAdmin(DisputeStatus? Status = DisputeStatus.Open, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<DisputeDto>>>, IPagedQuery;

/// <summary>Admin: one dispute.</summary>
public sealed record GetDisputeForAdmin(Guid DisputeTicketId) : IQuery<ErrorOr<DisputeDto>>;

/// <summary>Admin: the parties' chat about the disputed task (owner rule 4), newest first.</summary>
public sealed record GetDisputeChat(Guid DisputeTicketId, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<ChatMessageDto>>>, IPagedQuery;

public sealed class GetDisputesForAdminValidator : AbstractValidator<GetDisputesForAdmin>
{
    public GetDisputesForAdminValidator() => Include(new PagedQueryValidator());
}

public sealed class GetDisputeChatValidator : AbstractValidator<GetDisputeChat>
{
    public GetDisputeChatValidator() => Include(new PagedQueryValidator());
}

public sealed class GetDisputeHandler(IDisputeReadService readService) : IQueryHandler<GetDispute, ErrorOr<DisputeDto>>
{
    public async ValueTask<ErrorOr<DisputeDto>> Handle(GetDispute query, CancellationToken cancellationToken)
    {
        var dispute = await readService.GetAsync(query.DisputeTicketId, cancellationToken);
        if (dispute is null)
        {
            return DomainErrors.Dispute.NotFound;
        }

        return query.ActorAccountId == dispute.CustomerAccountId || query.ActorAccountId == dispute.ContractorAccountId
            ? dispute
            : DomainErrors.Dispute.NotParticipant;
    }
}

public sealed class GetDisputesForAdminHandler(IDisputeReadService readService)
    : IQueryHandler<GetDisputesForAdmin, ErrorOr<PagedResult<DisputeDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<DisputeDto>>> Handle(GetDisputesForAdmin query, CancellationToken cancellationToken) =>
        await readService.GetPageAsync(query.Status, query.Page, query.PageSize, cancellationToken);
}

public sealed class GetDisputeForAdminHandler(IDisputeReadService readService)
    : IQueryHandler<GetDisputeForAdmin, ErrorOr<DisputeDto>>
{
    public async ValueTask<ErrorOr<DisputeDto>> Handle(GetDisputeForAdmin query, CancellationToken cancellationToken) =>
        await readService.GetAsync(query.DisputeTicketId, cancellationToken) is { } dispute ? dispute : DomainErrors.Dispute.NotFound;
}

public sealed class GetDisputeChatHandler(IDisputeReadService disputes, IChatReadService chats)
    : IQueryHandler<GetDisputeChat, ErrorOr<PagedResult<ChatMessageDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<ChatMessageDto>>> Handle(GetDisputeChat query, CancellationToken cancellationToken)
    {
        var dispute = await disputes.GetAsync(query.DisputeTicketId, cancellationToken);
        if (dispute is null)
        {
            return DomainErrors.Dispute.NotFound;
        }

        return dispute.ChatChannelId is { } channelId
            ? await chats.GetMessagesAsync(channelId, query.Page, query.PageSize, cancellationToken)
            : new PagedResult<ChatMessageDto>([], query.Page, query.PageSize, 0);
    }
}

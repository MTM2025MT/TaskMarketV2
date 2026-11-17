using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Communication.Commands;
using TaskMarket.Application.Communication.Queries;

namespace TaskMarket.Api.Controllers;

public sealed record SendMessageRequest(string Text);

public sealed record SendMessageResponse(Guid MessageId);

/// <summary>Chat as plain REST (spec section 13, Phase 2). Participants only; checked in the handlers.</summary>
[Route("api/chats")]
[Authorize]
public sealed class ChatsController(ISender sender) : ApiController
{
    /// <summary>The caller's chats (paginated, most recent activity first).</summary>
    [HttpGet]
    [ProducesResponseType<PagedResult<ChatChannelDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine(
        [FromQuery] int page = 1, [FromQuery] int pageSize = Paging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetMyChats(User.GetAccountId(), page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>Read model: chat messages (paginated, newest first).</summary>
    [HttpGet("{id:guid}/messages")]
    [ProducesResponseType<PagedResult<ChatMessageDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMessages(
        Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = Paging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetChatMessages(User.GetAccountId(), id, page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>1.24 SendMessage.</summary>
    [HttpPost("{id:guid}/messages")]
    [ProducesResponseType<SendMessageResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Send(Guid id, SendMessageRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new SendMessage(User.GetAccountId(), id, request.Text), cancellationToken);
        return result.Match(ok => StatusCode(StatusCodes.Status201Created, new SendMessageResponse(ok.MessageId)), Problem);
    }

    /// <summary>1.25 MarkMessageAsRead (the recipient only).</summary>
    [HttpPost("{id:guid}/messages/{messageId:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MarkRead(Guid id, Guid messageId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new MarkMessageAsRead(User.GetAccountId(), id, messageId), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }
}

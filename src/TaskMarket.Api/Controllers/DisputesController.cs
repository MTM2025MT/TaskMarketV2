using System.Text.Json.Serialization;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Communication.Queries;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Execution.Queries;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Api.Controllers;

/// <summary>Dispute text and evidence links (owner rule 4: no uploads, D-121).</summary>
public sealed record DisputeEvidenceRequest(string Text, IReadOnlyList<string>? EvidenceUrls);

/// <summary>
/// 2.22 ruling: <c>outcome</c> is <c>ForContractor</c>, <c>ForCustomer</c> or <c>WithSplit</c>; <c>contractorPercent</c> (1–99) only
/// for a split; <c>note</c> is required.
/// </summary>
public sealed record ResolveDisputeRequest(
    [property: JsonConverter(typeof(JsonStringEnumConverter<DisputeOutcome>))] DisputeOutcome Outcome,
    int? ContractorPercent,
    string Note);

/// <summary>Disputes for the two parties of the contract (D-121).</summary>
[Route("api/disputes")]
[Authorize]
public sealed class DisputesController(ISender sender) : ApiController
{
    /// <summary>The dispute, its evidence and its outcome (the customer or the contractor of the contract).</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<DisputeDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetDispute(User.GetAccountId(), id), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>Add text and links to an open dispute (either party).</summary>
    [HttpPost("{id:guid}/evidence")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> AddEvidence(Guid id, DisputeEvidenceRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new AddDisputeEvidence(User.GetAccountId(), id, request.Text, request.EvidenceUrls), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }
}

/// <summary>Admin disputes: read model "Open disputes with evidence and chat" (spec section 11) and 2.22 ResolveDispute.</summary>
[Route("api/admin/disputes")]
[Authorize(Roles = Roles.Admin)]
public sealed class AdminDisputesController(ISender sender) : ApiController
{
    /// <summary>Disputes, newest first. <c>status</c>: Open (default), ResolvedForContractor, ResolvedForCustomer, ResolvedWithSplit or All.</summary>
    [HttpGet]
    [ProducesResponseType<PagedResult<DisputeDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll(
        [FromQuery] string status = nameof(DisputeStatus.Open),
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = Paging.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        DisputeStatus? filter = null;
        if (!string.Equals(status, "All", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<DisputeStatus>(status, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
            {
                return Problem([ErrorOr.Error.Validation("status", "Unknown dispute status.")]);
            }

            filter = parsed;
        }

        var result = await sender.Send(new GetDisputesForAdmin(filter, page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>One dispute with its evidence, its contract and escrow state.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<DisputeDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetDisputeForAdmin(id), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>The parties' chat about the disputed task, newest first (owner rule 4).</summary>
    [HttpGet("{id:guid}/chat")]
    [ProducesResponseType<PagedResult<ChatMessageDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChat(
        Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = Paging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetDisputeChat(id, page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>2.22 ResolveDispute (owner rule 5, D-122). The money moves in the background (P19, P14, P21).</summary>
    [HttpPost("{id:guid}/resolve")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Resolve(Guid id, ResolveDisputeRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new ResolveDispute(User.GetAccountId(), id, request.Outcome, request.ContractorPercent, request.Note), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }
}

/// <summary>Admin actions on contracts (D-125).</summary>
[Route("api/admin/job-contracts")]
[Authorize(Roles = Roles.Admin)]
public sealed class AdminJobContractsController(ISender sender) : ApiController
{
    /// <summary>Cancel a contract of a suspended contractor; the customer is refunded in full and the task goes back to Draft.</summary>
    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new AdminCancelContract(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }
}

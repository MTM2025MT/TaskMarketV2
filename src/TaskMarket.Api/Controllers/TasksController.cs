using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Application.Marketplace.Queries;

namespace TaskMarket.Api.Controllers;

public sealed record TaskDraftRequest(
    string Title,
    string? Description,
    int? CategoryId,
    string? City,
    string? Street,
    string? Building,
    string? AddressDetails,
    DateTime? ScheduledDateUtc,
    decimal? Budget,
    IReadOnlyList<string>? PhotoUrls);

public sealed record CreateTaskDraftResponse(Guid TaskId);

public sealed record SendDirectOfferRequest(Guid ContractorProfileId, decimal Price, DateTime ProposedDateUtc, string? Note = null);

public sealed record SendDirectOfferResponse(Guid DirectOfferId);

public sealed record SubmitBidRequest(decimal Price, DateTime ProposedDateUtc, string? Note = null);

public sealed record SubmitBidResponse(Guid BidId);

[Route("api/tasks")]
[Authorize]
public sealed class TasksController(ISender sender) : ApiController
{
    /// <summary>1.1 CreateTaskDraft. Category, city and date may be left empty in a draft.</summary>
    [HttpPost]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType<CreateTaskDraftResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(TaskDraftRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new CreateTaskDraft(User.GetAccountId(), request.Title, request.Description, request.CategoryId, request.City,
                request.Street, request.Building, request.AddressDetails, request.ScheduledDateUtc, request.Budget,
                request.PhotoUrls ?? []),
            cancellationToken);
        return result.Match(
            ok => CreatedAtAction(nameof(Get), new { id = ok.TaskId }, new CreateTaskDraftResponse(ok.TaskId)),
            Problem);
    }

    /// <summary>UpdateTaskDraft (D-036). Draft only.</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Update(Guid id, TaskDraftRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new UpdateTaskDraft(User.GetAccountId(), id, request.Title, request.Description, request.CategoryId, request.City,
                request.Street, request.Building, request.AddressDetails, request.ScheduledDateUtc, request.Budget,
                request.PhotoUrls ?? []),
            cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>The caller's own tasks (paginated).</summary>
    [HttpGet("mine")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType<PagedResult<TaskDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine(
        [FromQuery] int page = 1, [FromQuery] int pageSize = Paging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetMyTasks(User.GetAccountId(), page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>Read model: open tasks for bidding by category and city (paginated).</summary>
    [HttpGet("open")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType<PagedResult<TaskDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOpen(
        [FromQuery] int? categoryId,
        [FromQuery] string? city,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = Paging.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetOpenTasks(User.GetAccountId(), categoryId, city, page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>One task (its customer, contractors involved with it, or anyone while bidding is open).</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<TaskDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetTask(User.GetAccountId(), id), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>1.10 PublishTask.</summary>
    [HttpPost("{id:guid}/publish")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Publish(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new PublishTask(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>
    /// 2.12 RepostTask: a Closed task (contract cancelled, no-show, ...) goes back to Draft (D-116). Then set a new date and
    /// publish it or send a direct offer as usual.
    /// </summary>
    [HttpPost("{id:guid}/repost")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Repost(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RepostTask(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>
    /// CancelTaskBeforeHire (D-051): Draft, OfferPending or Published only; ends the open direct offer and closes open bids.
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CancelTaskBeforeHire(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>1.2 SendDirectOffer.</summary>
    [HttpPost("{id:guid}/direct-offers")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType<SendDirectOfferResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> SendDirectOffer(Guid id, SendDirectOfferRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new SendDirectOffer(User.GetAccountId(), id, request.ContractorProfileId, request.Price, request.ProposedDateUtc, request.Note),
            cancellationToken);
        return result.Match(
            ok => StatusCode(StatusCodes.Status201Created, new SendDirectOfferResponse(ok.DirectOfferId)),
            Problem);
    }

    /// <summary>Read model: offers and bids on my task (paginated, newest activity first).</summary>
    [HttpGet("{id:guid}/offers-and-bids")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType<PagedResult<NegotiationDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOffersAndBids(
        Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = Paging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetOffersAndBidsOnTask(User.GetAccountId(), id, page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>1.12 SubmitBid.</summary>
    [HttpPost("{id:guid}/bids")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType<SubmitBidResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> SubmitBid(Guid id, SubmitBidRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new SubmitBid(User.GetAccountId(), id, request.Price, request.ProposedDateUtc, request.Note), cancellationToken);
        return result.Match(ok => StatusCode(StatusCodes.Status201Created, new SubmitBidResponse(ok.BidId)), Problem);
    }
}

[Route("api/categories")]
[Authorize]
public sealed class CategoriesController(ISender sender) : ApiController
{
    /// <summary>Service categories (reference data, D-039).</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<CategoryDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetCategories(), cancellationToken);
        return result.Match(Ok, Problem);
    }
}

[Route("api/contractors")]
[Authorize(Roles = Roles.Customer)]
public sealed class ContractorsController(ISender sender) : ApiController
{
    /// <summary>Read model: available contractors by category and city (paginated).</summary>
    [HttpGet]
    [ProducesResponseType<PagedResult<ContractorSummaryDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAvailable(
        [FromQuery] int? categoryId,
        [FromQuery] string? city,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = Paging.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetAvailableContractors(categoryId, city, page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>Read model: contractor public profile with rating and past jobs.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<ContractorPublicProfileDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetContractorPublicProfile(id), cancellationToken);
        return result.Match(Ok, Problem);
    }
}

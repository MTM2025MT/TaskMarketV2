using ErrorOr;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Application.Marketplace.Queries;

namespace TaskMarket.Api.Controllers;

/// <summary>A counter offer or counter bid: a new price and proposed date, with an optional note (D-059).</summary>
public sealed record CounterRequest(decimal Price, DateTime ProposedDateUtc, string? Note = null);

/// <summary>Direct offers (rows 1.3 to 1.9). The side of the caller (customer or contractor) is checked in the handler.</summary>
[Route("api/direct-offers")]
[Authorize]
public sealed class DirectOffersController(ISender sender) : ApiController
{
    /// <summary>Read model: my offers (Contractor, paginated).</summary>
    [HttpGet("mine")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType<PagedResult<NegotiationDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine(
        [FromQuery] int page = 1, [FromQuery] int pageSize = Paging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetMyDirectOffers(User.GetAccountId(), page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>1.3 AcceptDirectOffer (Contractor).</summary>
    [HttpPost("{id:guid}/accept")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Accept(Guid id, CancellationToken cancellationToken) =>
        Run(new AcceptDirectOffer(User.GetAccountId(), id), cancellationToken);

    /// <summary>1.4 DeclineDirectOffer (Contractor).</summary>
    [HttpPost("{id:guid}/decline")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Decline(Guid id, CancellationToken cancellationToken) =>
        Run(new DeclineDirectOffer(User.GetAccountId(), id), cancellationToken);

    /// <summary>1.6 SubmitCounterOffer (Customer or Contractor).</summary>
    [HttpPost("{id:guid}/counter")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Counter(Guid id, CounterRequest request, CancellationToken cancellationToken) =>
        Run(new SubmitCounterOffer(User.GetAccountId(), id, request.Price, request.ProposedDateUtc, request.Note), cancellationToken);

    /// <summary>1.7 AcceptCounterOffer (the side that did not send the last offer).</summary>
    [HttpPost("{id:guid}/accept-counter")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> AcceptCounter(Guid id, CancellationToken cancellationToken) =>
        Run(new AcceptCounterOffer(User.GetAccountId(), id), cancellationToken);

    /// <summary>1.8 RejectCounterOffer (the side that did not send the last offer).</summary>
    [HttpPost("{id:guid}/reject-counter")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> RejectCounter(Guid id, CancellationToken cancellationToken) =>
        Run(new RejectCounterOffer(User.GetAccountId(), id), cancellationToken);

    /// <summary>1.9 EndDirectOfferNegotiation (Customer or Contractor).</summary>
    [HttpPost("{id:guid}/end-negotiation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> EndNegotiation(Guid id, CancellationToken cancellationToken) =>
        Run(new EndDirectOfferNegotiation(User.GetAccountId(), id), cancellationToken);

    private async Task<IActionResult> Run(ICommand<ErrorOr<Success>> command, CancellationToken cancellationToken)
    {
        var result = await sender.Send(command, cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }
}

/// <summary>Bids (rows 1.13 to 1.18). The side of the caller (customer or contractor) is checked in the handler.</summary>
[Route("api/bids")]
[Authorize]
public sealed class BidsController(ISender sender) : ApiController
{
    /// <summary>Read model: my bids (Contractor, paginated).</summary>
    [HttpGet("mine")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType<PagedResult<NegotiationDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine(
        [FromQuery] int page = 1, [FromQuery] int pageSize = Paging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetMyBids(User.GetAccountId(), page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>1.13 WithdrawBid (Contractor).</summary>
    [HttpPost("{id:guid}/withdraw")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Withdraw(Guid id, CancellationToken cancellationToken) =>
        Run(new WithdrawBid(User.GetAccountId(), id), cancellationToken);

    /// <summary>1.14 SubmitCounterBid (Customer or Contractor).</summary>
    [HttpPost("{id:guid}/counter")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Counter(Guid id, CounterRequest request, CancellationToken cancellationToken) =>
        Run(new SubmitCounterBid(User.GetAccountId(), id, request.Price, request.ProposedDateUtc, request.Note), cancellationToken);

    /// <summary>1.15 AcceptCounterBid (the side that did not send the last offer).</summary>
    [HttpPost("{id:guid}/accept-counter")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> AcceptCounter(Guid id, CancellationToken cancellationToken) =>
        Run(new AcceptCounterBid(User.GetAccountId(), id), cancellationToken);

    /// <summary>1.16 RejectCounterBid (the side that did not send the last offer).</summary>
    [HttpPost("{id:guid}/reject-counter")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> RejectCounter(Guid id, CancellationToken cancellationToken) =>
        Run(new RejectCounterBid(User.GetAccountId(), id), cancellationToken);

    /// <summary>1.17 EndBidNegotiation (Customer or Contractor; this bid only).</summary>
    [HttpPost("{id:guid}/end-negotiation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> EndNegotiation(Guid id, CancellationToken cancellationToken) =>
        Run(new EndBidNegotiation(User.GetAccountId(), id), cancellationToken);

    /// <summary>1.18 AcceptBid (Customer).</summary>
    [HttpPost("{id:guid}/accept")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Accept(Guid id, CancellationToken cancellationToken) =>
        Run(new AcceptBid(User.GetAccountId(), id), cancellationToken);

    private async Task<IActionResult> Run(ICommand<ErrorOr<Success>> command, CancellationToken cancellationToken)
    {
        var result = await sender.Send(command, cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }
}

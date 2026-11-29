using System.Text.Json.Serialization;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Finance.Queries;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Api.Controllers;

/// <summary>
/// D-112: what the Admin confirmed with the payment provider. <c>result</c> is <c>Succeeded</c> or <c>DidNotHappen</c>;
/// <c>providerReference</c> is required for Succeeded; <c>note</c> is always required.
/// </summary>
public sealed record RecordPaymentResultRequest(
    [property: JsonConverter(typeof(JsonStringEnumConverter<AdminPaymentResult>))] AdminPaymentResult Result,
    string? ProviderReference,
    string Note);

/// <summary>
/// Phase 4a Admin payment tools (D-109 to D-112): money problems that need a person. Every action is saved with the Admin's
/// account and the time (D-110).
/// </summary>
[Route("api/admin")]
[Authorize(Roles = Roles.Admin)]
public sealed class AdminPaymentsController(ISender sender) : ApiController
{
    /// <summary>
    /// Everything that needs an Admin: escrow waiting for confirmation past PaymentConfirmationMaxDuration, a void or refund
    /// that failed for good, and failed payouts. Newest change first.
    /// </summary>
    [HttpGet("payment-issues")]
    [ProducesResponseType<PagedResult<PaymentIssueDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetIssues(
        [FromQuery] int page = 1, [FromQuery] int pageSize = Paging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetPaymentIssues(page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>One escrow payment: amounts, status, every gateway call with its key, the last answer, every Admin action.</summary>
    [HttpGet("escrow-payments/{id:guid}")]
    [ProducesResponseType<EscrowPaymentDetailsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetEscrowPayment(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetEscrowPaymentDetails(id), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>One payout: amounts, fee, status, every gateway call with its key, the last answer, every Admin action.</summary>
    [HttpGet("payouts/{id:guid}")]
    [ProducesResponseType<PayoutDetailsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPayout(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetPayoutDetails(id), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>Ask the provider now about the stuck operation's key (D-111). Stores the answer; changes no money state.</summary>
    [HttpPost("escrow-payments/{id:guid}/check-gateway")]
    [ProducesResponseType<GatewayCheckResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CheckEscrowPayment(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CheckEscrowPaymentWithGateway(User.GetAccountId(), id), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>Ask the provider now about the failed payout's key (D-111). Stores the answer; changes no money state.</summary>
    [HttpPost("payouts/{id:guid}/check-gateway")]
    [ProducesResponseType<GatewayCheckResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CheckPayout(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CheckPayoutWithGateway(User.GetAccountId(), id), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>
    /// Record the result confirmed with the provider (D-112). Only while the payment needs an Admin; a second result → 409.
    /// </summary>
    [HttpPost("escrow-payments/{id:guid}/record-result")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RecordEscrowPaymentResult(
        Guid id, RecordPaymentResultRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new RecordEscrowPaymentResult(User.GetAccountId(), id, request.Result, request.ProviderReference, request.Note),
            cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>Record the result of a failed payout (D-112). DidNotHappen starts the next attempt with a new key.</summary>
    [HttpPost("payouts/{id:guid}/record-result")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RecordPayoutResult(Guid id, RecordPaymentResultRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new RecordPayoutResult(User.GetAccountId(), id, request.Result, request.ProviderReference, request.Note),
            cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }
}

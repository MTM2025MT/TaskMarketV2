using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Execution.Queries;
using TaskMarket.Application.Finance.Commands;

namespace TaskMarket.Api.Controllers;

/// <summary>An opaque token from the payment provider's client side. Card details never reach this API (D-078).</summary>
public sealed record AuthorizePaymentMethodRequest(string PaymentMethodToken);

/// <summary>Job contracts: read model and payment. CaptureEscrowFunds and CancelHire are System commands, not endpoints.</summary>
[Route("api/job-contracts")]
[Authorize]
public sealed class JobContractsController(ISender sender) : ApiController
{
    /// <summary>Read model: the caller's contracts, as customer or contractor (paginated, newest first).</summary>
    [HttpGet("mine")]
    [ProducesResponseType<PagedResult<JobContractDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine(
        [FromQuery] int page = 1, [FromQuery] int pageSize = Paging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetMyJobContracts(User.GetAccountId(), page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>Read model: contract status, scheduled date and escrow state (its customer or contractor).</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<JobContractDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetJobContract(User.GetAccountId(), id), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>
    /// 2.1 AuthorizePaymentMethod. On success the funds are captured in the background (P11): read the contract for the
    /// escrow state. A declined payment returns 409 and can be retried within the payment window; 503 means the provider
    /// gave no result, and a retry is safe.
    /// </summary>
    [HttpPost("{id:guid}/authorize-payment")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType<AuthorizePaymentMethodResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AuthorizePayment(
        Guid id, AuthorizePaymentMethodRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new AuthorizePaymentMethod(User.GetAccountId(), id, request.PaymentMethodToken), cancellationToken);
        return result.Match(Ok, Problem);
    }
}

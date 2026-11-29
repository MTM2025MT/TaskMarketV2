using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Execution.Queries;
using TaskMarket.Application.Finance.Commands;

namespace TaskMarket.Api.Controllers;

/// <summary>An opaque token from the payment provider's client side. Card details never reach this API (D-078).</summary>
public sealed record AuthorizePaymentMethodRequest(string PaymentMethodToken);

/// <summary>2.26 / 2.27: a rating from 1 to 5 and an optional comment (at most 1000 characters).</summary>
public sealed record ReviewRequest(int Rating, string? Comment);

/// <summary>
/// Job contracts: read model, payment, work and reviews. CaptureEscrowFunds, CancelHire, AutoApproveWork, ReleaseEscrowFunds
/// and PayoutContractor are System commands, not endpoints.
/// </summary>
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

    /// <summary>2.13 StartWork (the contract's contractor): only once the payment is held in escrow.</summary>
    [HttpPost("{id:guid}/start-work")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> StartWork(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new StartWork(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>
    /// 2.14 CompleteWork (the contract's contractor). The customer then approves or asks for a revision; without an answer
    /// the work is approved automatically after AutoApproveAfter (P16).
    /// </summary>
    [HttpPost("{id:guid}/complete-work")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> CompleteWork(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CompleteWork(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>2.15 ApproveWork (the contract's customer). The escrow is released and the contractor paid in the background.</summary>
    [HttpPost("{id:guid}/approve-work")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ApproveWork(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new ApproveWork(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>2.17 RequestRevision (the contract's customer), at most MaxRevisions times. Explain the changes in the chat.</summary>
    [HttpPost("{id:guid}/request-revision")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RequestRevision(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RequestRevision(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>
    /// 2.4 CancelTask (the contract's customer): only after payment and before the work starts (D-113). Free until
    /// CancellationFreeBefore before the scheduled date; later the cancellation fee goes to the contractor and the rest is
    /// refunded in the background.
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CancelTask(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>
    /// 2.5 WithdrawFromTask (the contract's contractor): only after payment and before the work starts (D-113). The customer is
    /// refunded in full.
    /// </summary>
    [HttpPost("{id:guid}/withdraw")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Withdraw(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new WithdrawFromTask(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>
    /// 2.18 RejectWork (the contract's customer): only while the work waits for approval. Either side may then raise a dispute
    /// until the dispute window ends; without one the customer is refunded in full (D-119).
    /// </summary>
    [HttpPost("{id:guid}/reject-work")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RejectWork(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RejectWork(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>
    /// 2.19 RaiseDispute (the customer or the contractor of the contract): when the work is completed, or rejected and the
    /// dispute window is open. One dispute per contract. Evidence is text and http(s) links (D-121).
    /// </summary>
    [HttpPost("{id:guid}/dispute")]
    [ProducesResponseType<RaiseDisputeResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RaiseDispute(Guid id, DisputeEvidenceRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new RaiseDispute(User.GetAccountId(), id, request.Text, request.EvidenceUrls), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>2.26 ReviewContractor (the contract's customer), once, after the work is approved and paid out of escrow.</summary>
    [HttpPost("{id:guid}/review-contractor")]
    [Authorize(Roles = Roles.Customer)]
    [ProducesResponseType<ReviewResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReviewContractor(Guid id, ReviewRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new ReviewContractor(User.GetAccountId(), id, request.Rating, request.Comment), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>2.27 ReviewCustomer (the contract's contractor), once, after the work is approved and paid out of escrow.</summary>
    [HttpPost("{id:guid}/review-customer")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType<ReviewResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReviewCustomer(Guid id, ReviewRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new ReviewCustomer(User.GetAccountId(), id, request.Rating, request.Comment), cancellationToken);
        return result.Match(Ok, Problem);
    }
}

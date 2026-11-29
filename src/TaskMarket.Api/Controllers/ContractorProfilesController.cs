using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Identity.Commands;
using TaskMarket.Application.Identity.Queries;

namespace TaskMarket.Api.Controllers;

public sealed record SubmitContractorProfileRequest(
    string DisplayName,
    string PhoneNumber,
    string? Bio,
    string City,
    IReadOnlyList<int> CategoryIds,
    IReadOnlyList<string> VerificationDocumentUrls);

public sealed record UpdateContractorProfileRequest(string City, IReadOnlyList<int> CategoryIds, string? Bio, string PhoneNumber);
public sealed record SubmitContractorProfileResponse(Guid ContractorProfileId);
public sealed record RejectContractorIdentityRequest(string Reason);

[Route("api/contractor-profiles")]
[Authorize]
public sealed class ContractorProfilesController(ISender sender) : ApiController
{
    /// <summary>0.5 SubmitContractorProfile (first time, or again after a rejection).</summary>
    [HttpPost]
    [ProducesResponseType<SubmitContractorProfileResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Submit(SubmitContractorProfileRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new SubmitContractorProfile(
                User.GetAccountId(), request.DisplayName, request.PhoneNumber, request.Bio, request.City, request.CategoryIds ?? [],
                request.VerificationDocumentUrls ?? []),
            cancellationToken);
        return result.Match(
            ok => StatusCode(StatusCodes.Status201Created, new SubmitContractorProfileResponse(ok.ContractorProfileId)),
            Problem);
    }

    /// <summary>UpdateContractorProfile (D-057): city, skills, bio and phone of an active profile, no re-verification.</summary>
    [HttpPut("me")]
    [Authorize(Roles = Roles.Contractor)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Update(UpdateContractorProfileRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new UpdateContractorProfile(User.GetAccountId(), request.City, request.CategoryIds ?? [], request.Bio, request.PhoneNumber),
            cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    [HttpGet("me")]
    [ProducesResponseType<ContractorProfileDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine(CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetMyContractorProfile(User.GetAccountId()), cancellationToken);
        return result.Match(Ok, Problem);
    }
}

[Route("api/admin/contractor-profiles")]
[Authorize(Roles = Roles.Admin)]
public sealed class AdminContractorProfilesController(ISender sender) : ApiController
{
    /// <summary>Read model: profiles awaiting verification (paginated).</summary>
    [HttpGet("awaiting-verification")]
    [ProducesResponseType<PagedResult<ContractorProfileDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAwaitingVerification(
        [FromQuery] int page = 1, [FromQuery] int pageSize = Paging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(new GetProfilesAwaitingVerification(page, pageSize), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>0.6 VerifyContractorIdentity.</summary>
    [HttpPost("{id:guid}/verify")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Verify(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new VerifyContractorIdentity(id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>Lift a suspension (D-125). The contractor can take new work again; his penalty count stays.</summary>
    [HttpPost("{id:guid}/lift-suspension")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> LiftSuspension(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new LiftContractorSuspension(User.GetAccountId(), id), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>0.7 RejectContractorIdentity.</summary>
    [HttpPost("{id:guid}/reject")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Reject(Guid id, RejectContractorIdentityRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RejectContractorIdentity(id, request.Reason), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }
}

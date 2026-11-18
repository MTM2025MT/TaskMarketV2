using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Identity.Commands;
using TaskMarket.Application.Identity.Queries;

namespace TaskMarket.Api.Controllers;

public sealed record UpdateMyAccountRequest(string FirstName, string LastName, string PhoneNumber);

[Route("api/accounts")]
[Authorize]
public sealed class AccountsController(ISender sender) : ApiController
{
    /// <summary>The caller's account: email, names, phone, current roles and contractor profile status (D-067).</summary>
    [HttpGet("me")]
    [ProducesResponseType<MyAccountDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine(CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetMyAccount(User.GetAccountId()), cancellationToken);
        return result.Match(Ok, Problem);
    }

    /// <summary>UpdateMyAccount (D-061): the caller's first name, last name and phone.</summary>
    [HttpPut("me")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UpdateMine(UpdateMyAccountRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new UpdateMyAccount(User.GetAccountId(), request.FirstName, request.LastName, request.PhoneNumber),
            cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }
}

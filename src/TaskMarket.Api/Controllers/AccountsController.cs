using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Identity.Commands;

namespace TaskMarket.Api.Controllers;

public sealed record UpdateMyAccountRequest(string FirstName, string LastName, string PhoneNumber);

[Route("api/accounts")]
[Authorize]
public sealed class AccountsController(ISender sender) : ApiController
{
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

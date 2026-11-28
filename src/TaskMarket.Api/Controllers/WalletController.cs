using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Finance.Queries;

namespace TaskMarket.Api.Controllers;

/// <summary>The customer's discount credit (CustomerWallet, D-115).</summary>
[Route("api/wallet")]
[Authorize(Roles = Roles.Customer)]
public sealed class WalletController(ISender sender) : ApiController
{
    /// <summary>Read model "Discount credit balance" (spec section 11): balance and the credits received.</summary>
    [HttpGet("me")]
    [ProducesResponseType<WalletDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine(CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetMyWallet(User.GetAccountId()), cancellationToken);
        return result.Match(Ok, Problem);
    }
}

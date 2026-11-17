using System.Security.Claims;
using TaskMarket.Application.Common.Security;

namespace TaskMarket.Api.Common;

public static class ClaimsPrincipalExtensions
{
    /// <summary>The UserAccount id of the caller (claim "account_id").</summary>
    public static Guid GetAccountId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(AppClaims.AccountId), out var id) ? id : Guid.Empty;
}

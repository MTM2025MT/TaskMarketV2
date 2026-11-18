using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Api.Common;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Identity.Commands;

namespace TaskMarket.Api.Controllers;

public sealed record RegisterRequest(string Email, string Password, string FirstName, string LastName, string PhoneNumber);
public sealed record RegisterResponse(Guid UserAccountId);
public sealed record ConfirmEmailRequest(Guid UserAccountId, string Token);
public sealed record ResendVerificationRequest(string Email);
public sealed record LoginRequest(string Email, string Password);
public sealed record AccessTokenResponse(string AccessToken, DateTime ExpiresAtUtc);

[Route("api/auth")]
[AllowAnonymous]
public sealed class AuthController(ISender sender) : ApiController
{
    public const string RefreshCookieName = "taskmarket_refresh";

    /// <summary>0.1 RegisterAccount.</summary>
    [HttpPost("register")]
    [ProducesResponseType<RegisterResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RegisterAccount(request.Email, request.Password, request.FirstName, request.LastName, request.PhoneNumber), cancellationToken);
        return result.Match(
            ok => StatusCode(StatusCodes.Status201Created, new RegisterResponse(ok.UserAccountId)),
            Problem);
    }

    /// <summary>0.3 ConfirmUserAccount (the link in the verification email).</summary>
    [HttpPost("confirm-email")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ConfirmEmail(ConfirmEmailRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new ConfirmUserAccount(request.UserAccountId, request.Token), cancellationToken);
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>0.4 ResendVerificationToken.</summary>
    [HttpPost("resend-verification")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ResendVerification(ResendVerificationRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new ResendVerificationToken(request.Email), cancellationToken);
        return result.Match(_ => Accepted(), Problem);
    }

    [HttpPost("login")]
    [ProducesResponseType<AccessTokenResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new Login(request.Email, request.Password), cancellationToken);
        return result.Match(TokensResponse, Problem);
    }

    /// <summary>Uses the HttpOnly refresh cookie; rotates it and returns a new access token.</summary>
    [HttpPost("refresh")]
    [ProducesResponseType<AccessTokenResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(CancellationToken cancellationToken)
    {
        var refreshToken = Request.Cookies[RefreshCookieName] ?? string.Empty;
        var result = await sender.Send(new RefreshAccessToken(refreshToken), cancellationToken);
        return result.Match(TokensResponse, errors =>
        {
            Response.Cookies.Delete(RefreshCookieName, CookieOptions(DateTime.UnixEpoch));
            return Problem(errors);
        });
    }

    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        await sender.Send(new Logout(Request.Cookies[RefreshCookieName]), cancellationToken);
        Response.Cookies.Delete(RefreshCookieName, CookieOptions(DateTime.UnixEpoch));
        return NoContent();
    }

    private IActionResult TokensResponse(AuthTokens tokens)
    {
        Response.Cookies.Append(RefreshCookieName, tokens.RefreshToken, CookieOptions(tokens.RefreshTokenExpiresAtUtc));
        return Ok(new AccessTokenResponse(tokens.AccessToken, tokens.AccessTokenExpiresAtUtc));
    }

    private static CookieOptions CookieOptions(DateTime expiresAtUtc) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/api/auth",
        Expires = new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc)),
    };
}

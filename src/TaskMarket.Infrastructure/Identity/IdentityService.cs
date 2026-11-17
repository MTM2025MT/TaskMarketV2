using System.Text;
using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using TaskMarket.Application.Common.Abstractions;

namespace TaskMarket.Infrastructure.Identity;

internal sealed class IdentityService(UserManager<ApplicationUser> userManager) : IIdentityService
{
    private static readonly Error InvalidCredentials =
        Error.Unauthorized("Auth.InvalidCredentials", "Email or password is incorrect.");

    public async Task<ErrorOr<int>> CreateUserAsync(string email, string password, CancellationToken cancellationToken)
    {
        var user = new ApplicationUser { UserName = email, Email = email };
        var result = await userManager.CreateAsync(user, password);
        if (result.Succeeded)
        {
            return user.Id;
        }

        return result.Errors
            .Select(e => e.Code is "DuplicateUserName" or "DuplicateEmail"
                ? Error.Conflict("Account.EmailTaken", "An account with this email already exists.")
                : Error.Validation($"Password.{e.Code}", e.Description))
            .DistinctBy(e => e.Code)
            .ToList();
    }

    public async Task<string> GenerateEmailConfirmationTokenAsync(int identityUserId)
    {
        var user = await userManager.FindByIdAsync(identityUserId.ToString())
            ?? throw new InvalidOperationException($"Identity user {identityUserId} not found.");
        var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
        return WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
    }

    public async Task<ErrorOr<Success>> ConfirmEmailAsync(int identityUserId, string urlSafeToken)
    {
        var user = await userManager.FindByIdAsync(identityUserId.ToString());
        if (user is null)
        {
            return Error.NotFound("UserAccount.NotFound", "The account was not found.");
        }

        string token;
        try
        {
            token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(urlSafeToken));
        }
        catch (FormatException)
        {
            return Error.Validation("UserAccount.InvalidVerificationToken", "The verification token is invalid.");
        }

        var result = await userManager.ConfirmEmailAsync(user, token);
        return result.Succeeded
            ? Result.Success
            : Error.Validation("UserAccount.InvalidVerificationToken", "The verification token is invalid.");
    }

    public async Task<ErrorOr<IdentityUserInfo>> CheckCredentialsAsync(string email, string password)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            return InvalidCredentials;
        }

        if (await userManager.IsLockedOutAsync(user))
        {
            return Error.Unauthorized("Auth.LockedOut", "Too many failed attempts. Try again later.");
        }

        if (!await userManager.CheckPasswordAsync(user, password))
        {
            await userManager.AccessFailedAsync(user);
            return InvalidCredentials;
        }

        await userManager.ResetAccessFailedCountAsync(user);
        return new IdentityUserInfo(user.Id, user.Email!, user.EmailConfirmed);
    }

    public async Task EnsureInRoleAsync(int identityUserId, string role)
    {
        var user = await userManager.FindByIdAsync(identityUserId.ToString())
            ?? throw new InvalidOperationException($"Identity user {identityUserId} not found.");

        if (!await userManager.IsInRoleAsync(user, role))
        {
            var result = await userManager.AddToRoleAsync(user, role);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Could not add role {role}: {string.Join(", ", result.Errors.Select(e => e.Description))}");
            }
        }
    }
}

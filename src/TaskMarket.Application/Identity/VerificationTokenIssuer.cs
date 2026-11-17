using System.Net;
using ErrorOr;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Application.Identity;

public enum VerificationTokenIssueKind
{
    /// <summary>0.2 SendVerificationToken (System, after registration).</summary>
    Send,

    /// <summary>0.4 ResendVerificationToken (Guest).</summary>
    Resend,
}

/// <summary>
/// Shared by SendVerificationToken and ResendVerificationToken: applies the domain rule, generates Identity's
/// confirmation token, emails the link and saves. Nothing is saved if the email cannot be sent, so the
/// outbox retries the policy.
/// </summary>
public sealed class VerificationTokenIssuer(
    IIdentityService identityService,
    IEmailSender emailSender,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<AccountOptions> accountOptions)
{
    public async Task<ErrorOr<Success>> IssueAsync(
        UserAccount account, VerificationTokenIssueKind kind, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var expiresAt = now + accountOptions.Value.EmailConfirmationTokenLifetime;

        var result = kind == VerificationTokenIssueKind.Send
            ? account.SendVerificationToken(expiresAt, now)
            : account.ResendVerificationToken(expiresAt, now);
        if (result.IsError)
        {
            return result.Errors;
        }

        var token = await identityService.GenerateEmailConfirmationTokenAsync(account.IdentityUserId);
        var link = $"{accountOptions.Value.ConfirmEmailUrl}?accountId={account.Id}&token={token}";

        await emailSender.SendAsync(
            new EmailMessage(
                account.Email,
                "Confirm your TaskMarket account",
                $"<p>Welcome to TaskMarket.</p><p><a href=\"{WebUtility.HtmlEncode(link)}\">Confirm your account</a>. " +
                $"The link expires at {expiresAt:yyyy-MM-dd HH:mm} UTC.</p>",
                $"Welcome to TaskMarket. Confirm your account: {link} (expires at {expiresAt:yyyy-MM-dd HH:mm} UTC)."),
            cancellationToken);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

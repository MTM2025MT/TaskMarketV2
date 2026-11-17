using ErrorOr;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>0.2 System SendVerificationToken -> VerificationTokenSent. Sent by P1. Never exposed as an endpoint.</summary>
public sealed record SendVerificationToken(Guid UserAccountId) : ICommand<ErrorOr<Success>>;

public sealed class SendVerificationTokenHandler(
    IUserAccountRepository accounts,
    VerificationTokenIssuer issuer,
    IClock clock) : ICommandHandler<SendVerificationToken, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(SendVerificationToken command, CancellationToken cancellationToken)
    {
        var account = await accounts.GetByIdAsync(command.UserAccountId, cancellationToken);
        if (account is null)
        {
            return DomainErrors.UserAccount.NotFound;
        }

        // System command: if the state has moved on (already confirmed, or a valid token was already sent), do nothing.
        if (account.IsConfirmed || account.HasValidVerificationToken(clock.UtcNow))
        {
            return Result.Success;
        }

        return await issuer.IssueAsync(account, VerificationTokenIssueKind.Send, cancellationToken);
    }
}

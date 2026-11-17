using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>0.4 Guest ResendVerificationToken -> VerificationTokenSent. Only for unconfirmed accounts.</summary>
public sealed record ResendVerificationToken(string Email) : ICommand<ErrorOr<Success>>;

public sealed class ResendVerificationTokenValidator : AbstractValidator<ResendVerificationToken>
{
    public ResendVerificationTokenValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
    }
}

public sealed class ResendVerificationTokenHandler(
    IUserAccountRepository accounts,
    VerificationTokenIssuer issuer) : ICommandHandler<ResendVerificationToken, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(ResendVerificationToken command, CancellationToken cancellationToken)
    {
        var account = await accounts.GetByEmailAsync(command.Email.Trim().ToLowerInvariant(), cancellationToken);
        if (account is null)
        {
            return DomainErrors.UserAccount.NotFound;
        }

        return await issuer.IssueAsync(account, VerificationTokenIssueKind.Resend, cancellationToken);
    }
}

using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>0.3 Guest ConfirmUserAccount -> UserConfirmed / VerificationTokenExpired.</summary>
public sealed record ConfirmUserAccount(Guid UserAccountId, string Token) : ICommand<ErrorOr<Success>>;

public sealed class ConfirmUserAccountValidator : AbstractValidator<ConfirmUserAccount>
{
    public ConfirmUserAccountValidator()
    {
        RuleFor(x => x.UserAccountId).NotEmpty();
        RuleFor(x => x.Token).NotEmpty();
    }
}

public sealed class ConfirmUserAccountHandler(
    IUserAccountRepository accounts,
    IIdentityService identityService,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<ConfirmUserAccount, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(ConfirmUserAccount command, CancellationToken cancellationToken)
    {
        var account = await accounts.GetByIdAsync(command.UserAccountId, cancellationToken);
        if (account is null)
        {
            return DomainErrors.UserAccount.NotFound;
        }

        var now = clock.UtcNow;
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Only check Identity's token when the domain would accept the confirmation; an expired token
        // must still produce VerificationTokenExpired below, whatever the token text is.
        if (!account.IsConfirmed && account.HasValidVerificationToken(now))
        {
            var identityResult = await identityService.ConfirmEmailAsync(account.IdentityUserId, command.Token);
            if (identityResult.IsError)
            {
                return DomainErrors.UserAccount.InvalidVerificationToken;
            }
        }

        var result = account.Confirm(now);

        // Save in both cases: on success UserConfirmed, on expiry VerificationTokenExpired must reach the outbox
        // before the error is returned.
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return result;
    }
}

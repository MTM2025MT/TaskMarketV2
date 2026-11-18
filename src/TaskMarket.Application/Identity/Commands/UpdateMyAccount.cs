using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>Logged-in user UpdateMyAccount -> UserAccountUpdated (D-061, not in spec section 7).</summary>
public sealed record UpdateMyAccount(Guid UserAccountId, string FirstName, string LastName, string PhoneNumber)
    : ICommand<ErrorOr<Success>>;

public sealed class UpdateMyAccountValidator : AbstractValidator<UpdateMyAccount>
{
    public UpdateMyAccountValidator()
    {
        RuleFor(x => x.UserAccountId).NotEmpty();
        RuleFor(x => x.FirstName).ValidPersonName();
        RuleFor(x => x.LastName).ValidPersonName();
        RuleFor(x => x.PhoneNumber).ValidPhoneNumber();
    }
}

public sealed class UpdateMyAccountHandler(
    IUserAccountRepository accounts,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<UpdateMyAccount, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(UpdateMyAccount command, CancellationToken cancellationToken)
    {
        var account = await accounts.GetByIdAsync(command.UserAccountId, cancellationToken);
        if (account is null)
        {
            return DomainErrors.UserAccount.NotFound;
        }

        var result = account.UpdateDetails(command.FirstName, command.LastName, command.PhoneNumber, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

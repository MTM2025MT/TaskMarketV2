using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>0.1 Guest RegisterAccount -> AccountRegistered (triggers P1).</summary>
public sealed record RegisterAccount(string Email, string Password, string FirstName, string LastName, string PhoneNumber)
    : ICommand<ErrorOr<RegisterAccountResult>>;

public sealed record RegisterAccountResult(Guid UserAccountId);

public sealed class RegisterAccountValidator : AbstractValidator<RegisterAccount>
{
    public RegisterAccountValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(128);
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.PhoneNumber).NotEmpty().MaximumLength(30).Matches(@"^\+?[0-9 ()\-]{5,30}$")
            .WithMessage("Phone number may contain digits, spaces, parentheses, dashes and a leading +.");
    }
}

public sealed class RegisterAccountHandler(
    IIdentityService identityService,
    IUserAccountRepository accounts,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<RegisterAccount, ErrorOr<RegisterAccountResult>>
{
    public async ValueTask<ErrorOr<RegisterAccountResult>> Handle(RegisterAccount command, CancellationToken cancellationToken)
    {
        var email = command.Email.Trim().ToLowerInvariant();
        var now = clock.UtcNow;

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var created = await identityService.CreateUserAsync(email, command.Password, cancellationToken);
        if (created.IsError)
        {
            return created.Errors;
        }

        // One account can be both Customer and Contractor (spec section 15); everyone starts as Customer.
        await identityService.EnsureInRoleAsync(created.Value, Roles.Customer);

        var registered = UserAccount.Register(
            created.Value, email, command.FirstName, command.LastName, command.PhoneNumber, now);
        if (registered.IsError)
        {
            return registered.Errors; // the transaction is not committed, so the Identity user is rolled back
        }

        var account = registered.Value;
        accounts.Add(account);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new RegisterAccountResult(account.Id);
    }
}

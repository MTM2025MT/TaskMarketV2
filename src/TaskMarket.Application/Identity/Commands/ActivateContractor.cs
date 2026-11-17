using ErrorOr;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Security;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>0.8 System ActivateContractor -> ContractorActivated. Sent by P2. Never exposed as an endpoint.</summary>
public sealed record ActivateContractor(Guid ContractorProfileId) : ICommand<ErrorOr<Success>>;

public sealed class ActivateContractorHandler(
    IContractorProfileRepository profiles,
    IUserAccountRepository accounts,
    IIdentityService identityService,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<ActivateContractor, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(ActivateContractor command, CancellationToken cancellationToken)
    {
        var profile = await profiles.GetByIdAsync(command.ContractorProfileId, cancellationToken);
        if (profile is null)
        {
            return DomainErrors.ContractorProfile.NotFound;
        }

        // System command: state has moved on, nothing to do.
        if (profile.Status == ContractorProfileStatus.Active)
        {
            return Result.Success;
        }

        var account = await accounts.GetByIdAsync(profile.UserAccountId, cancellationToken);
        if (account is null)
        {
            return DomainErrors.UserAccount.NotFound;
        }

        var result = profile.Activate(clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await identityService.EnsureInRoleAsync(account.IdentityUserId, Roles.Contractor);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return result;
    }
}

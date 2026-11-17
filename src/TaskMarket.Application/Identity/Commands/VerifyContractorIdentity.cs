using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>0.6 Admin VerifyContractorIdentity -> ContractorIdentityVerified (triggers P2).</summary>
public sealed record VerifyContractorIdentity(Guid ContractorProfileId) : ICommand<ErrorOr<Success>>;

public sealed class VerifyContractorIdentityValidator : AbstractValidator<VerifyContractorIdentity>
{
    public VerifyContractorIdentityValidator() => RuleFor(x => x.ContractorProfileId).NotEmpty();
}

public sealed class VerifyContractorIdentityHandler(
    IContractorProfileRepository profiles,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<VerifyContractorIdentity, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(VerifyContractorIdentity command, CancellationToken cancellationToken)
    {
        var profile = await profiles.GetByIdAsync(command.ContractorProfileId, cancellationToken);
        if (profile is null)
        {
            return DomainErrors.ContractorProfile.NotFound;
        }

        var result = profile.VerifyIdentity(clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

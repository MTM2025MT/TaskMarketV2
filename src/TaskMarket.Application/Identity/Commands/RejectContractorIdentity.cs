using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>0.7 Admin RejectContractorIdentity -> ContractorIdentityRejected (contractor may resubmit).</summary>
public sealed record RejectContractorIdentity(Guid ContractorProfileId, string Reason) : ICommand<ErrorOr<Success>>;

public sealed class RejectContractorIdentityValidator : AbstractValidator<RejectContractorIdentity>
{
    public RejectContractorIdentityValidator()
    {
        RuleFor(x => x.ContractorProfileId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

public sealed class RejectContractorIdentityHandler(
    IContractorProfileRepository profiles,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<RejectContractorIdentity, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(RejectContractorIdentity command, CancellationToken cancellationToken)
    {
        var profile = await profiles.GetByIdAsync(command.ContractorProfileId, cancellationToken);
        if (profile is null)
        {
            return DomainErrors.ContractorProfile.NotFound;
        }

        var result = profile.RejectIdentity(command.Reason, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

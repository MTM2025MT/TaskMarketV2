using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>
/// Contractor UpdateContractorProfile -> ContractorProfileUpdated (D-057, not in spec section 7).
/// After activation: change city, skills, bio and phone. No new verification.
/// </summary>
public sealed record UpdateContractorProfile(
    Guid UserAccountId,
    string City,
    IReadOnlyList<int> CategoryIds,
    string? Bio,
    string PhoneNumber) : ICommand<ErrorOr<Success>>;

public sealed class UpdateContractorProfileValidator : AbstractValidator<UpdateContractorProfile>
{
    public UpdateContractorProfileValidator()
    {
        RuleFor(x => x.UserAccountId).NotEmpty();
        RuleFor(x => x.City).NotEmpty().MaximumLength(100);
        RuleFor(x => x.CategoryIds).NotEmpty().Must(ids => ids.Count <= 20).WithMessage("At most 20 categories.");
        RuleFor(x => x.Bio).MaximumLength(1000);
        RuleFor(x => x.PhoneNumber).NotEmpty().MaximumLength(30);
    }
}

public sealed class UpdateContractorProfileHandler(
    IContractorProfileRepository profiles,
    IServiceCategoryLookup categories,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<UpdateContractorProfile, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(UpdateContractorProfile command, CancellationToken cancellationToken)
    {
        var profile = await profiles.GetByUserAccountIdAsync(command.UserAccountId, cancellationToken);
        if (profile is null)
        {
            return DomainErrors.ContractorProfile.NotFound;
        }

        if (!await categories.AllExistAsync(command.CategoryIds.Distinct().ToList(), cancellationToken))
        {
            return DomainErrors.ServiceCategory.NotFound;
        }

        var result = profile.Update(command.City, command.CategoryIds, command.Bio, command.PhoneNumber, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

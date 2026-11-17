using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Application.Identity.Commands;

/// <summary>0.5 Contractor SubmitContractorProfile -> ProfileSubmitted (first time, or resubmit after rejection).</summary>
public sealed record SubmitContractorProfile(
    Guid UserAccountId,
    string DisplayName,
    string PhoneNumber,
    string? Bio,
    string City,
    IReadOnlyList<int> CategoryIds,
    IReadOnlyList<string> VerificationDocumentUrls) : ICommand<ErrorOr<SubmitContractorProfileResult>>;

public sealed record SubmitContractorProfileResult(Guid ContractorProfileId);

public sealed class SubmitContractorProfileValidator : AbstractValidator<SubmitContractorProfile>
{
    public SubmitContractorProfileValidator()
    {
        RuleFor(x => x.UserAccountId).NotEmpty();
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.PhoneNumber).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Bio).MaximumLength(1000);
        RuleFor(x => x.City).NotEmpty().MaximumLength(100);
        RuleFor(x => x.CategoryIds).NotEmpty().Must(ids => ids.Count <= 20).WithMessage("At most 20 categories.");
        RuleFor(x => x.VerificationDocumentUrls).NotEmpty()
            .Must(d => d.Count <= ContractorProfile.MaxVerificationDocuments)
            .WithMessage($"At most {ContractorProfile.MaxVerificationDocuments} verification documents.");
        RuleForEach(x => x.VerificationDocumentUrls).NotEmpty().MaximumLength(2000);
    }
}

public sealed class SubmitContractorProfileHandler(
    IUserAccountRepository accounts,
    IContractorProfileRepository profiles,
    IServiceCategoryLookup categories,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<SubmitContractorProfile, ErrorOr<SubmitContractorProfileResult>>
{
    public async ValueTask<ErrorOr<SubmitContractorProfileResult>> Handle(
        SubmitContractorProfile command, CancellationToken cancellationToken)
    {
        var account = await accounts.GetByIdAsync(command.UserAccountId, cancellationToken);
        if (account is null)
        {
            return DomainErrors.UserAccount.NotFound;
        }

        if (!account.IsConfirmed)
        {
            return DomainErrors.UserAccount.NotConfirmed;
        }

        if (!await categories.AllExistAsync(command.CategoryIds.Distinct().ToList(), cancellationToken))
        {
            return DomainErrors.ServiceCategory.NotFound;
        }

        var now = clock.UtcNow;
        var existing = await profiles.GetByUserAccountIdAsync(account.Id, cancellationToken);
        if (existing is not null)
        {
            var resubmitted = existing.Resubmit(
                command.DisplayName, command.PhoneNumber, command.Bio, command.City, command.CategoryIds,
                command.VerificationDocumentUrls, now);
            if (resubmitted.IsError)
            {
                return resubmitted.Errors;
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            return new SubmitContractorProfileResult(existing.Id);
        }

        var submitted = ContractorProfile.Submit(
            account.Id, command.DisplayName, command.PhoneNumber, command.Bio, command.City, command.CategoryIds,
                command.VerificationDocumentUrls, now);
        if (submitted.IsError)
        {
            return submitted.Errors;
        }

        profiles.Add(submitted.Value);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new SubmitContractorProfileResult(submitted.Value.Id);
    }
}

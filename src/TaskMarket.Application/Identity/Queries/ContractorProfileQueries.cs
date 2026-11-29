using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Identity.Queries;

public sealed record ContractorProfileDto(
    Guid Id,
    Guid UserAccountId,
    string Email,
    string DisplayName,
    string PhoneNumber,
    string? Bio,
    string Status,
    DateTime SubmittedAtUtc,
    DateTime? VerifiedAtUtc,
    string? RejectionReason,
    DateTime? ActivatedAtUtc,
    bool IsAvailableForMatching,
    string City,
    IReadOnlyList<int> CategoryIds,
    IReadOnlyList<string> VerificationDocumentUrls,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    bool IsSuspended = false,
    int PenaltyCount = 0,
    string? LastPenaltyLevel = null,
    decimal OpenFineAmount = 0m);

/// <summary>Read side for contractor profiles, implemented in Infrastructure (no tracking, DTO projection).</summary>
public interface IContractorProfileReadService
{
    Task<PagedResult<ContractorProfileDto>> GetAwaitingVerificationAsync(int page, int pageSize, CancellationToken cancellationToken);
    Task<ContractorProfileDto?> GetByUserAccountIdAsync(Guid userAccountId, CancellationToken cancellationToken);
}

/// <summary>Read model "Profiles awaiting verification" (Admin, before VerifyContractorIdentity).</summary>
public sealed record GetProfilesAwaitingVerification(int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<ContractorProfileDto>>>;

public sealed class GetProfilesAwaitingVerificationValidator : AbstractValidator<GetProfilesAwaitingVerification>
{
    public GetProfilesAwaitingVerificationValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, Paging.MaxPageSize);
    }
}

public sealed class GetProfilesAwaitingVerificationHandler(IContractorProfileReadService readService)
    : IQueryHandler<GetProfilesAwaitingVerification, ErrorOr<PagedResult<ContractorProfileDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<ContractorProfileDto>>> Handle(
        GetProfilesAwaitingVerification query, CancellationToken cancellationToken) =>
        await readService.GetAwaitingVerificationAsync(query.Page, query.PageSize, cancellationToken);
}

public sealed record GetMyContractorProfile(Guid UserAccountId) : IQuery<ErrorOr<ContractorProfileDto>>;

public sealed class GetMyContractorProfileHandler(IContractorProfileReadService readService)
    : IQueryHandler<GetMyContractorProfile, ErrorOr<ContractorProfileDto>>
{
    public async ValueTask<ErrorOr<ContractorProfileDto>> Handle(GetMyContractorProfile query, CancellationToken cancellationToken)
    {
        var profile = await readService.GetByUserAccountIdAsync(query.UserAccountId, cancellationToken);
        return profile is null ? DomainErrors.ContractorProfile.NotFound : profile;
    }
}

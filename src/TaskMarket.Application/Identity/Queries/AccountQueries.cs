using ErrorOr;
using Mediator;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Identity.Queries;

/// <summary>The caller's own account (D-067). ContractorProfileStatus is null when there is no contractor profile.</summary>
public sealed record MyAccountDto(
    string Email,
    string FirstName,
    string LastName,
    string? PhoneNumber,
    IReadOnlyList<string> Roles,
    string? ContractorProfileStatus);

/// <summary>Read side for accounts, implemented in Infrastructure (no tracking, DTO projection).</summary>
public interface IAccountReadService
{
    Task<MyAccountDto?> GetMyAccountAsync(Guid userAccountId, CancellationToken cancellationToken);
}

public sealed record GetMyAccount(Guid UserAccountId) : IQuery<ErrorOr<MyAccountDto>>;

public sealed class GetMyAccountHandler(IAccountReadService readService) : IQueryHandler<GetMyAccount, ErrorOr<MyAccountDto>>
{
    public async ValueTask<ErrorOr<MyAccountDto>> Handle(GetMyAccount query, CancellationToken cancellationToken)
    {
        var account = await readService.GetMyAccountAsync(query.UserAccountId, cancellationToken);
        return account is null ? DomainErrors.UserAccount.NotFound : account;
    }
}

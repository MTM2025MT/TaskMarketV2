using TaskMarket.Domain.Identity;

namespace TaskMarket.Application.Identity.Abstractions;

/// <summary>One repository per aggregate root.</summary>
public interface IUserAccountRepository
{
    Task<UserAccount?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<UserAccount?> GetByEmailAsync(string email, CancellationToken cancellationToken);
    void Add(UserAccount account);
}

public interface IContractorProfileRepository
{
    Task<ContractorProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<ContractorProfile?> GetByUserAccountIdAsync(Guid userAccountId, CancellationToken cancellationToken);
    void Add(ContractorProfile profile);
}

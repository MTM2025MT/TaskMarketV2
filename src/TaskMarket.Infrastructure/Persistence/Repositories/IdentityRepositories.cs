using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Infrastructure.Persistence.Repositories;

internal sealed class UserAccountRepository(AppDbContext dbContext) : IUserAccountRepository
{
    public Task<UserAccount?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.UserAccounts.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<UserAccount?> GetByEmailAsync(string email, CancellationToken cancellationToken) =>
        dbContext.UserAccounts.FirstOrDefaultAsync(x => x.Email == email, cancellationToken);

    public void Add(UserAccount account) => dbContext.UserAccounts.Add(account);
}

internal sealed class ContractorProfileRepository(AppDbContext dbContext) : IContractorProfileRepository
{
    public Task<ContractorProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.ContractorProfiles.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<ContractorProfile?> GetByUserAccountIdAsync(Guid userAccountId, CancellationToken cancellationToken) =>
        dbContext.ContractorProfiles.FirstOrDefaultAsync(x => x.UserAccountId == userAccountId, cancellationToken);

    public void Add(ContractorProfile profile) => dbContext.ContractorProfiles.Add(profile);
}

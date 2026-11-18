using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Identity.Queries;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

internal sealed class AccountReadService(AppDbContext dbContext) : IAccountReadService
{
    public async Task<MyAccountDto?> GetMyAccountAsync(Guid userAccountId, CancellationToken cancellationToken)
    {
        var account = await (
            from a in dbContext.UserAccounts.AsNoTracking()
            join p in dbContext.ContractorProfiles.AsNoTracking() on a.Id equals p.UserAccountId into profiles
            from p in profiles.DefaultIfEmpty()
            where a.Id == userAccountId
            select new
            {
                a.IdentityUserId,
                a.Email,
                a.FirstName,
                a.LastName,
                a.PhoneNumber,
                ProfileStatus = p == null ? (ContractorProfileStatus?)null : p.Status,
            }).FirstOrDefaultAsync(cancellationToken);

        if (account is null)
        {
            return null;
        }

        // Current roles from the database: a new Contractor role shows here before the access token is refreshed.
        var roles = await (
            from userRole in dbContext.UserRoles.AsNoTracking()
            join role in dbContext.Roles.AsNoTracking() on userRole.RoleId equals role.Id
            where userRole.UserId == account.IdentityUserId
            orderby role.Name
            select role.Name!).ToListAsync(cancellationToken);

        return new MyAccountDto(account.Email, account.FirstName, account.LastName, account.PhoneNumber, roles,
            account.ProfileStatus?.ToString());
    }
}

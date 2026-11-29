using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Finance.Queries;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

internal sealed class WalletReadService(AppDbContext dbContext) : IWalletReadService
{
    public async Task<WalletDto> GetAsync(Guid customerAccountId, CancellationToken cancellationToken)
    {
        var wallet = await dbContext.CustomerWallets.AsNoTracking()
            .FirstOrDefaultAsync(w => w.CustomerAccountId == customerAccountId, cancellationToken);
        return wallet is null
            ? new WalletDto(0m, [])
            : new WalletDto(wallet.Balance, wallet.Credits
                .OrderByDescending(c => c.IssuedAtUtc)
                .Select(c => new DiscountCreditDto(c.JobContractId, c.Amount, c.IssuedAtUtc))
                .ToList());
    }
}

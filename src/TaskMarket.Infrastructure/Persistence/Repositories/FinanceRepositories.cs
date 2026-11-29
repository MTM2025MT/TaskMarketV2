using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Infrastructure.Persistence.Repositories;

internal sealed class PayoutRepository(AppDbContext dbContext) : IPayoutRepository
{
    public Task<Payout?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.Payouts.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<Payout?> GetByEscrowPaymentIdAsync(Guid escrowPaymentId, CancellationToken cancellationToken) =>
        dbContext.Payouts.FirstOrDefaultAsync(x => x.EscrowPaymentId == escrowPaymentId, cancellationToken);

    public void Add(Payout payout) => dbContext.Payouts.Add(payout);
}

internal sealed class EscrowPaymentRepository(AppDbContext dbContext) : IEscrowPaymentRepository
{
    public Task<EscrowPayment?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.EscrowPayments.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<EscrowPayment?> GetByJobContractIdAsync(Guid jobContractId, CancellationToken cancellationToken) =>
        dbContext.EscrowPayments.FirstOrDefaultAsync(x => x.JobContractId == jobContractId, cancellationToken);

    public void Add(EscrowPayment payment) => dbContext.EscrowPayments.Add(payment);

    public async Task<IReadOnlyList<PendingPaymentConfirmation>> GetAwaitingConfirmationAsync(
        DateTime authorizationInFlightBeforeUtc, CancellationToken cancellationToken) =>
        await dbContext.EscrowPayments.AsNoTracking()
            .Where(x => !x.NeedsAdmin
                        && (x.Status == EscrowPaymentStatus.AwaitingConfirmation
                            || (x.Status == EscrowPaymentStatus.Authorizing
                                && (x.ConfirmationStartedAtUtc != null || x.UpdatedAtUtc <= authorizationInFlightBeforeUtc))))
            .OrderBy(x => x.UpdatedAtUtc)
            .Select(x => new PendingPaymentConfirmation(x.Id, x.Status == EscrowPaymentStatus.AwaitingConfirmation))
            .ToListAsync(cancellationToken);
}

internal sealed class CustomerWalletRepository(AppDbContext dbContext) : ICustomerWalletRepository
{
    public Task<CustomerWallet?> GetByCustomerAsync(Guid customerAccountId, CancellationToken cancellationToken) =>
        dbContext.CustomerWallets.FirstOrDefaultAsync(x => x.CustomerAccountId == customerAccountId, cancellationToken);

    public void Add(CustomerWallet wallet) => dbContext.CustomerWallets.Add(wallet);
}

internal sealed class ContractorFineRepository(AppDbContext dbContext) : IContractorFineRepository
{
    public Task<bool> ExistsForContractAsync(Guid jobContractId, CancellationToken cancellationToken) =>
        dbContext.ContractorFines.AnyAsync(x => x.JobContractId == jobContractId, cancellationToken);

    public async Task<IReadOnlyList<ContractorFine>> GetOpenOfContractorAsync(Guid contractorProfileId, CancellationToken cancellationToken) =>
        await dbContext.ContractorFines
            .Where(x => x.ContractorProfileId == contractorProfileId && x.Status == ContractorFineStatus.Open)
            .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public void Add(ContractorFine fine) => dbContext.ContractorFines.Add(fine);
}

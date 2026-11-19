using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Infrastructure.Persistence.Repositories;

internal sealed class EscrowPaymentRepository(AppDbContext dbContext) : IEscrowPaymentRepository
{
    public Task<EscrowPayment?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.EscrowPayments.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<EscrowPayment?> GetByJobContractIdAsync(Guid jobContractId, CancellationToken cancellationToken) =>
        dbContext.EscrowPayments.FirstOrDefaultAsync(x => x.JobContractId == jobContractId, cancellationToken);

    public void Add(EscrowPayment payment) => dbContext.EscrowPayments.Add(payment);
}

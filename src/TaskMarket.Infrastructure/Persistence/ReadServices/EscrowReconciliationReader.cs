using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

/// <summary>
/// Daily reconciliation queries (D-087). Phase 3a pairs only "contract Funded" with "escrow Funded"; Phase 3b must add the
/// later contract and escrow states (work started, released, ...) to these pairs.
/// </summary>
internal sealed class EscrowReconciliationReader(AppDbContext dbContext) : IEscrowReconciliationReader
{
    public async Task<IReadOnlyList<PaymentProblem>> FindMismatchesAsync(DateTime settledBeforeUtc, CancellationToken cancellationToken)
    {
        var contracts = dbContext.JobContracts.AsNoTracking();
        var payments = dbContext.EscrowPayments.AsNoTracking();

        // A Funded contract must have a Funded escrow holding the contract price.
        var fundedContracts = await (
            from c in contracts
            where c.Status == JobContractStatus.Funded
            join e in payments on c.Id equals e.JobContractId into escrows
            from e in escrows.DefaultIfEmpty()
            where e == null || e.Status != EscrowPaymentStatus.Funded || e.Amount != c.Price
            select new
            {
                ContractId = c.Id,
                c.Price,
                EscrowId = (Guid?)e!.Id,
                EscrowStatus = (EscrowPaymentStatus?)e.Status,
                Amount = (decimal?)e.Amount,
            }).ToListAsync(cancellationToken);

        // A Funded escrow must have a Funded contract (after the grace period the outbox needs to copy it).
        var fundedEscrows = await (
            from e in payments
            where e.Status == EscrowPaymentStatus.Funded && e.FundedAtUtc <= settledBeforeUtc
            join c in contracts on e.JobContractId equals c.Id
            where c.Status != JobContractStatus.Funded
            select new { ContractId = c.Id, ContractStatus = c.Status, EscrowId = e.Id }).ToListAsync(cancellationToken);

        // A capture, void or refund that has not moved for the whole grace period lost its retry job.
        var stuck = await payments
            .Where(e => (e.Status == EscrowPaymentStatus.Capturing || e.Status == EscrowPaymentStatus.Voiding
                         || e.Status == EscrowPaymentStatus.Refunding)
                        && e.UpdatedAtUtc <= settledBeforeUtc)
            .Select(e => new { e.JobContractId, EscrowId = e.Id, e.Status, e.UpdatedAtUtc })
            .ToListAsync(cancellationToken);

        var problems = new List<PaymentProblem>();
        problems.AddRange(fundedContracts.Select(m => new PaymentProblem(
            PaymentProblemKind.ReconciliationMismatch, m.ContractId, m.EscrowId,
            m.EscrowId is null
                ? "The contract is Funded but has no escrow payment."
                : $"The contract is Funded (price {m.Price}) but its escrow is {m.EscrowStatus} holding {m.Amount}.")));
        problems.AddRange(fundedEscrows.Select(m => new PaymentProblem(
            PaymentProblemKind.ReconciliationMismatch, m.ContractId, m.EscrowId,
            $"The escrow is Funded but the contract is {m.ContractStatus}.")));
        problems.AddRange(stuck.Select(m => new PaymentProblem(
            PaymentProblemKind.ReconciliationMismatch, m.JobContractId, m.EscrowId,
            $"The escrow has been {m.Status} since {m.UpdatedAtUtc:u} without a result.")));
        return problems;
    }
}

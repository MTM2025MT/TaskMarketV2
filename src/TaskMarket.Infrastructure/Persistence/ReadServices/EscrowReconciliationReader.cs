using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

/// <summary>
/// Daily reconciliation queries (D-087), extended to the Phase 3b states (D-105). The pairs that must agree:
/// contract Funded / WorkStarted / WorkCompleted with escrow Funded; contract WorkApproved with escrow Released; escrow
/// Released with a payout that finished. Anything the outbox may still be copying gets the grace period.
/// </summary>
internal sealed class EscrowReconciliationReader(AppDbContext dbContext) : IEscrowReconciliationReader
{
    private static readonly JobContractStatus[] FundedWork =
        [JobContractStatus.Funded, JobContractStatus.WorkStarted, JobContractStatus.WorkCompleted];

    private static readonly JobContractStatus[] FundedOrApproved =
        [JobContractStatus.Funded, JobContractStatus.WorkStarted, JobContractStatus.WorkCompleted, JobContractStatus.WorkApproved];

    public async Task<IReadOnlyList<PaymentProblem>> FindMismatchesAsync(DateTime settledBeforeUtc, CancellationToken cancellationToken)
    {
        var contracts = dbContext.JobContracts.AsNoTracking();
        var payments = dbContext.EscrowPayments.AsNoTracking();
        var payouts = dbContext.Payouts.AsNoTracking();

        // A funded contract (also while the work runs) must have a Funded escrow holding the contract price.
        var fundedContracts = await (
            from c in contracts
            where FundedWork.Contains(c.Status)
            join e in payments on c.Id equals e.JobContractId into escrows
            from e in escrows.DefaultIfEmpty()
            where e == null || e.Status != EscrowPaymentStatus.Funded || e.Amount != c.Price
            select new ContractMismatch(c.Id, c.Status, c.Price, (Guid?)e!.Id, (EscrowPaymentStatus?)e.Status, (decimal?)e.Amount))
            .ToListAsync(cancellationToken);

        // An approved contract must have a Released escrow of the contract price; a Funded one only within the grace period.
        var approvedContracts = await (
            from c in contracts
            where c.Status == JobContractStatus.WorkApproved
            join e in payments on c.Id equals e.JobContractId into escrows
            from e in escrows.DefaultIfEmpty()
            where e == null
                  || e.Amount != c.Price
                  || (e.Status != EscrowPaymentStatus.Released
                      && !(e.Status == EscrowPaymentStatus.Funded && c.ApprovedAtUtc > settledBeforeUtc))
            select new ContractMismatch(c.Id, c.Status, c.Price, (Guid?)e!.Id, (EscrowPaymentStatus?)e.Status, (decimal?)e.Amount))
            .ToListAsync(cancellationToken);

        // A Funded escrow (after the grace period the outbox needs to copy it) must have a funded or approved contract.
        var fundedEscrows = await (
            from e in payments
            where e.Status == EscrowPaymentStatus.Funded && e.FundedAtUtc <= settledBeforeUtc
            join c in contracts on e.JobContractId equals c.Id
            where !FundedOrApproved.Contains(c.Status)
            select new { ContractId = c.Id, ContractStatus = c.Status, EscrowId = e.Id }).ToListAsync(cancellationToken);

        // A Released escrow must belong to an approved contract.
        var releasedEscrows = await (
            from e in payments
            where e.Status == EscrowPaymentStatus.Released
            join c in contracts on e.JobContractId equals c.Id
            where c.Status != JobContractStatus.WorkApproved
            select new { ContractId = c.Id, ContractStatus = c.Status, EscrowId = e.Id }).ToListAsync(cancellationToken);

        // A Released escrow must get a payout of its amount within the grace period.
        var unpaid = await (
            from e in payments
            where e.Status == EscrowPaymentStatus.Released && e.ReleasedAtUtc <= settledBeforeUtc
            join p in payouts on e.Id equals p.EscrowPaymentId into found
            from p in found.DefaultIfEmpty()
            where p == null || p.GrossAmount != e.Amount
            select new { e.JobContractId, EscrowId = e.Id, e.Amount, Gross = (decimal?)p!.GrossAmount }).ToListAsync(cancellationToken);

        // A capture, void or refund that has not moved for the whole grace period lost its retry job.
        var stuck = await payments
            .Where(e => (e.Status == EscrowPaymentStatus.Capturing || e.Status == EscrowPaymentStatus.Voiding
                         || e.Status == EscrowPaymentStatus.Refunding)
                        && e.UpdatedAtUtc <= settledBeforeUtc)
            .Select(e => new { e.JobContractId, EscrowId = e.Id, e.Status, e.UpdatedAtUtc })
            .ToListAsync(cancellationToken);

        // Likewise a payout in progress or waiting for its next attempt.
        var stuckPayouts = await payouts
            .Where(p => (p.Status == PayoutStatus.Paying || p.Status == PayoutStatus.Declined) && p.UpdatedAtUtc <= settledBeforeUtc)
            .Select(p => new { p.JobContractId, EscrowId = p.EscrowPaymentId, p.Status, p.UpdatedAtUtc })
            .ToListAsync(cancellationToken);

        var problems = new List<PaymentProblem>();
        problems.AddRange(fundedContracts.Concat(approvedContracts).Select(m => new PaymentProblem(
            PaymentProblemKind.ReconciliationMismatch, m.ContractId, m.EscrowId,
            m.EscrowId is null
                ? $"The contract is {m.ContractStatus} but has no escrow payment."
                : $"The contract is {m.ContractStatus} (price {m.Price}) but its escrow is {m.EscrowStatus} holding {m.Amount}.")));
        problems.AddRange(fundedEscrows.Select(m => new PaymentProblem(
            PaymentProblemKind.ReconciliationMismatch, m.ContractId, m.EscrowId,
            $"The escrow is Funded but the contract is {m.ContractStatus}.")));
        problems.AddRange(releasedEscrows.Select(m => new PaymentProblem(
            PaymentProblemKind.ReconciliationMismatch, m.ContractId, m.EscrowId,
            $"The escrow is Released but the contract is {m.ContractStatus}.")));
        problems.AddRange(unpaid.Select(m => new PaymentProblem(
            PaymentProblemKind.ReconciliationMismatch, m.JobContractId, m.EscrowId,
            m.Gross is null
                ? $"The escrow of {m.Amount} was released but no payout was started."
                : $"The escrow of {m.Amount} was released but its payout is for {m.Gross}.")));
        problems.AddRange(stuck.Select(m => new PaymentProblem(
            PaymentProblemKind.ReconciliationMismatch, m.JobContractId, m.EscrowId,
            $"The escrow has been {m.Status} since {m.UpdatedAtUtc:u} without a result.")));
        problems.AddRange(stuckPayouts.Select(m => new PaymentProblem(
            PaymentProblemKind.ReconciliationMismatch, m.JobContractId, m.EscrowId,
            $"The contractor payout has been {m.Status} since {m.UpdatedAtUtc:u} without a result.")));
        return problems;
    }

    private sealed record ContractMismatch(
        Guid ContractId, JobContractStatus ContractStatus, decimal Price, Guid? EscrowId, EscrowPaymentStatus? EscrowStatus,
        decimal? Amount);
}

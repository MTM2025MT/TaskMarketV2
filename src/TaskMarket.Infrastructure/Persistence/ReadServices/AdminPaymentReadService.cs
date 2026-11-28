using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Finance.Queries;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

/// <summary>Admin payment tools (D-109, D-110). Items needing an Admin are few, so both lists are merged in memory.</summary>
internal sealed class AdminPaymentReadService(AppDbContext dbContext) : IAdminPaymentReadService
{
    private static readonly EscrowPaymentStatus[] StuckStatuses =
    [
        EscrowPaymentStatus.Authorizing, EscrowPaymentStatus.AwaitingConfirmation,
        EscrowPaymentStatus.VoidFailed, EscrowPaymentStatus.RefundFailed,
    ];

    public async Task<PagedResult<PaymentIssueDto>> GetIssuesAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        var payments = await dbContext.EscrowPayments.AsNoTracking()
            .Where(p => p.NeedsAdmin && StuckStatuses.Contains(p.Status))
            .ToListAsync(cancellationToken);
        var payouts = await dbContext.Payouts.AsNoTracking()
            .Where(p => p.NeedsAdmin && p.Status == PayoutStatus.Failed)
            .ToListAsync(cancellationToken);

        var issues = payments
            .Select(p => new PaymentIssueDto("EscrowPayment", p.Id, p.Id, null, p.JobContractId, p.StuckOperation!.Value.ToString(),
                p.Status.ToString(), p.Amount, p.LastFailureCode, p.UpdatedAtUtc))
            .Concat(payouts.Select(p => new PaymentIssueDto("Payout", p.Id, p.EscrowPaymentId, p.Id, p.JobContractId,
                nameof(PaymentOperation.Payout), p.Status.ToString(), p.NetAmount, p.LastFailureCode, p.UpdatedAtUtc)))
            .OrderByDescending(i => i.SinceUtc).ThenBy(i => i.Id)
            .ToList();
        return new PagedResult<PaymentIssueDto>(issues.Skip((page - 1) * pageSize).Take(pageSize).ToList(), page, pageSize, issues.Count);
    }

    public async Task<EscrowPaymentDetailsDto?> GetEscrowPaymentAsync(Guid escrowPaymentId, CancellationToken cancellationToken)
    {
        var p = await dbContext.EscrowPayments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == escrowPaymentId, cancellationToken);
        if (p is null)
        {
            return null;
        }

        var contractStatus = await dbContext.JobContracts.AsNoTracking()
            .Where(c => c.Id == p.JobContractId).Select(c => c.Status).FirstAsync(cancellationToken);
        var payoutId = await dbContext.Payouts.AsNoTracking()
            .Where(x => x.EscrowPaymentId == p.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
        var entries = await EntriesAsync(dbContext.PaymentAuditEntries.Where(e => e.EscrowPaymentId == p.Id && e.PayoutId == null),
            cancellationToken);
        var (last, calls, actions) = Split(entries);
        return new EscrowPaymentDetailsDto(p.Id, p.JobContractId, contractStatus.ToString(), p.CustomerAccountId, p.Amount,
            p.Status.ToString(), p.NeedsAdmin, p.StuckOperation?.ToString(), p.StuckOperationKey(), p.AuthorizationAttempt,
            p.GatewayRetryCount, p.GatewayAuthorizationReference, p.GatewayCaptureReference, p.GatewayVoidReference,
            p.GatewayRefundReference, p.LastFailureCode, p.ConfirmationStartedAtUtc, p.CreatedAtUtc, p.UpdatedAtUtc, payoutId,
            last, calls, actions);
    }

    public async Task<PayoutDetailsDto?> GetPayoutAsync(Guid payoutId, CancellationToken cancellationToken)
    {
        var p = await dbContext.Payouts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == payoutId, cancellationToken);
        if (p is null)
        {
            return null;
        }

        var entries = await EntriesAsync(dbContext.PaymentAuditEntries.Where(e => e.PayoutId == p.Id), cancellationToken);
        var (last, calls, actions) = Split(entries);
        return new PayoutDetailsDto(p.Id, p.EscrowPaymentId, p.JobContractId, p.ContractorProfileId, p.GrossAmount,
            p.PlatformFeePercent, p.PlatformFee, p.NetAmount, p.Status.ToString(), p.NeedsAdmin, p.Attempt, p.RetryCount,
            p.IdempotencyKey(), p.GatewayReference, p.LastFailureCode, p.CreatedAtUtc, p.UpdatedAtUtc, p.PaidOutAtUtc,
            last, calls, actions);
    }

    /// <summary>Oldest first, with the Admin's email for Admin rows.</summary>
    private async Task<List<PaymentAuditEntryDto>> EntriesAsync(IQueryable<PaymentAuditEntry> source, CancellationToken cancellationToken) =>
        await (
            from e in source.AsNoTracking()
            join a in dbContext.UserAccounts.AsNoTracking() on e.AdminAccountId equals a.Id into admins
            from a in admins.DefaultIfEmpty()
            orderby e.AtUtc, e.Id
            select new PaymentAuditEntryDto(e.Kind.ToString(), e.Operation.ToString(), e.IdempotencyKey, e.Outcome, e.Reference,
                e.FailureCode, e.AdminAccountId, a == null ? null : a.Email, e.Note, e.AtUtc))
            .ToListAsync(cancellationToken);

    /// <summary>
    /// The last answer from the provider (a call, a system lookup or an Admin check), the system's calls and lookups, and the
    /// Admin actions (checks and recorded results).
    /// </summary>
    private static (PaymentAuditEntryDto? Last, List<PaymentAuditEntryDto> Calls, List<PaymentAuditEntryDto> Actions) Split(
        List<PaymentAuditEntryDto> entries)
    {
        var answers = entries.Where(e => e.Kind != nameof(PaymentAuditKind.AdminRecordedResult)).ToList();
        var calls = entries.Where(e => e.Kind is nameof(PaymentAuditKind.GatewayCall) or nameof(PaymentAuditKind.StatusCheck)).ToList();
        var actions = entries.Where(e => e.Kind is nameof(PaymentAuditKind.AdminCheck) or nameof(PaymentAuditKind.AdminRecordedResult))
            .ToList();
        return (answers.LastOrDefault(), calls, actions);
    }
}

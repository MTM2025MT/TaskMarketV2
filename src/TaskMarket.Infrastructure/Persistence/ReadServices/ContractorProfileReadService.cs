using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Identity.Queries;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Infrastructure.Persistence.ReadServices;

internal sealed class ContractorProfileReadService(AppDbContext dbContext) : IContractorProfileReadService
{
    public async Task<PagedResult<ContractorProfileDto>> GetAwaitingVerificationAsync(
        int page, int pageSize, CancellationToken cancellationToken)
    {
        Expression<Func<ContractorProfile, bool>> awaiting = p => p.Status == ContractorProfileStatus.Submitted;

        var total = await dbContext.ContractorProfiles.CountAsync(awaiting, cancellationToken);
        var rows = await Rows(awaiting, q => q.OrderByDescending(p => p.CreatedAtUtc).ThenBy(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize))
            .ToListAsync(cancellationToken);

        // The join does not keep the order of the paged subquery (D-058: newest first).
        var items = rows.OrderByDescending(r => r.CreatedAtUtc).ThenBy(r => r.Id).Select(ToDto).ToList();
        return new PagedResult<ContractorProfileDto>(items, page, pageSize, total);
    }

    public async Task<ContractorProfileDto?> GetByUserAccountIdAsync(Guid userAccountId, CancellationToken cancellationToken)
    {
        var row = await Rows(p => p.UserAccountId == userAccountId).FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        // D-124: the open amount of his fines, still to be taken from his next payouts.
        var openFines = await dbContext.ContractorFines.AsNoTracking()
            .Where(f => f.ContractorProfileId == row.Id && f.Status == ContractorFineStatus.Open)
            .SumAsync(f => f.Amount - f.PaidAmount, cancellationToken);
        return ToDto(row) with { OpenFineAmount = openFines };
    }

    /// <summary>Filters (and optionally orders/pages) profiles first, then joins the account email and projects.</summary>
    private IQueryable<Row> Rows(
        Expression<Func<ContractorProfile, bool>> filter,
        Func<IQueryable<ContractorProfile>, IQueryable<ContractorProfile>>? shape = null)
    {
        var profiles = dbContext.ContractorProfiles.AsNoTracking().Where(filter);
        if (shape is not null)
        {
            profiles = shape(profiles);
        }

        return from p in profiles
               join a in dbContext.UserAccounts.AsNoTracking() on p.UserAccountId equals a.Id
               select new Row(
                   p.Id, p.UserAccountId, a.Email, p.DisplayName, p.PhoneNumber, p.Bio, p.Status,
                   p.SubmittedAtUtc, p.VerifiedAtUtc, p.RejectionReason, p.ActivatedAtUtc, p.IsSuspended,
                   p.City, p.Skills.OrderBy(s => s.CategoryId).Select(s => s.CategoryId).ToList(), p.VerificationDocumentUrls, p.CreatedAtUtc, p.UpdatedAtUtc,
                   p.PenaltyCount, p.Penalties.OrderByDescending(x => x.Number).Select(x => (PenaltyLevel?)x.Level).FirstOrDefault());
    }

    private static ContractorProfileDto ToDto(Row r) => new(
        r.Id, r.UserAccountId, r.Email, r.DisplayName, r.PhoneNumber, r.Bio, r.Status.ToString(),
        r.SubmittedAtUtc, r.VerifiedAtUtc, r.RejectionReason, r.ActivatedAtUtc,
        r.Status == ContractorProfileStatus.Active && !r.IsSuspended,
        r.City, r.CategoryIds.ToList(), r.VerificationDocumentUrls.ToList(), r.CreatedAtUtc, r.UpdatedAtUtc, r.IsSuspended,
        r.PenaltyCount, r.LastPenaltyLevel?.ToString());

    private sealed record Row(
        Guid Id, Guid UserAccountId, string Email, string DisplayName, string PhoneNumber, string? Bio,
        ContractorProfileStatus Status, DateTime SubmittedAtUtc, DateTime? VerifiedAtUtc, string? RejectionReason,
        DateTime? ActivatedAtUtc, bool IsSuspended, string City, IReadOnlyList<int> CategoryIds,
        IReadOnlyList<string> VerificationDocumentUrls, DateTime CreatedAtUtc, DateTime UpdatedAtUtc, int PenaltyCount,
        PenaltyLevel? LastPenaltyLevel);
}

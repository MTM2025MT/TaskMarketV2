using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Application.Execution.Queries;

/// <summary>Escrow state of a contract. Gateway references are never returned.</summary>
public sealed record EscrowStateDto(
    string Status,
    decimal Amount,
    int? AuthorizationAttempt,
    string? LastFailureCode,
    DateTime? AuthorizedAtUtc,
    DateTime? FundedAtUtc,
    DateTime? ReleasedAtUtc = null,
    decimal? RefundAmount = null,
    decimal? ContractorShareAmount = null,
    DateTime? RefundedAtUtc = null);

/// <summary>The contractor's payout (D-108): shown to the contractor only. Gateway references are never returned.</summary>
public sealed record PayoutStateDto(
    string Status,
    decimal GrossAmount,
    decimal PlatformFeePercent,
    decimal PlatformFee,
    decimal NetAmount,
    int Attempt,
    DateTime? PaidOutAtUtc,
    decimal FineDeducted = 0m);

/// <summary>A review of the contract (2.26, 2.27); both parties see both reviews.</summary>
public sealed record ReviewDto(Guid ReviewId, string Side, int Rating, string? Comment, DateTime CreatedAtUtc);

/// <summary>Read model "Contract status, scheduled date, escrow state" (spec section 11), with the work of Phase 3b.</summary>
public sealed record JobContractDto(
    Guid Id,
    Guid TaskId,
    string TaskTitle,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ScheduledDateUtc,
    string Status,
    DateTime HiredAtUtc,
    DateTime PaymentDueAtUtc,
    DateTime? HireCancelledAtUtc,
    DateTime? FundedAtUtc,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    EscrowStateDto? Escrow,
    DateTime? WorkStartedAtUtc = null,
    DateTime? WorkCompletedAtUtc = null,
    DateTime? AutoApproveAtUtc = null,
    int RevisionCount = 0,
    DateTime? ApprovedAtUtc = null,
    bool ApprovedAutomatically = false,
    PayoutStateDto? Payout = null,
    IReadOnlyList<ReviewDto>? Reviews = null,
    DateTime? CancelledAtUtc = null,
    DateTime? NoShowAtUtc = null,
    DateTime? RejectedAtUtc = null,
    DateTime? DisputeWindowEndsAtUtc = null,
    Guid? DisputeTicketId = null,
    string? DisputeOutcome = null)
{
    public const string EscrowPending = "Pending";

    /// <summary>
    /// The customer sees the full payment state but not the payout (the fee is the contractor's business, D-108). The
    /// contractor only learns whether the money is in escrow or released: declined payments are the customer's private
    /// information (D-080).
    /// </summary>
    public JobContractDto ForViewer(Guid accountId)
    {
        if (accountId == CustomerAccountId)
        {
            return this with { Payout = null };
        }

        // Phase 4b (D-118): after a cancellation the contractor also sees that the money went back, and his part of it.
        var shown = Escrow?.Status is nameof(EscrowPaymentStatus.Funded) or nameof(EscrowPaymentStatus.Released)
            or nameof(EscrowPaymentStatus.Refunded) or nameof(EscrowPaymentStatus.PartiallyRefunded);
        return this with
        {
            Escrow = shown
                ? new EscrowStateDto(Escrow!.Status, Price, null, null, null, Escrow.FundedAtUtc, Escrow.ReleasedAtUtc, null,
                    Escrow.ContractorShareAmount, Escrow.RefundedAtUtc)
                : new EscrowStateDto(EscrowPending, Price, null, null, null, null),
        };
    }
}

/// <summary>Read side of contracts, implemented in Infrastructure (no tracking, DTO projection).</summary>
public interface IJobContractReadService
{
    Task<JobContractDto?> GetAsync(Guid jobContractId, CancellationToken cancellationToken);

    /// <summary>Contracts where the account is the customer or the contractor, newest first (D-058).</summary>
    Task<PagedResult<JobContractDto>> GetForAccountAsync(Guid accountId, int page, int pageSize, CancellationToken cancellationToken);
}

/// <summary>One contract, for its customer or contractor.</summary>
public sealed record GetJobContract(Guid ActorAccountId, Guid JobContractId) : IQuery<ErrorOr<JobContractDto>>;

public sealed class GetJobContractHandler(IJobContractReadService readService)
    : IQueryHandler<GetJobContract, ErrorOr<JobContractDto>>
{
    public async ValueTask<ErrorOr<JobContractDto>> Handle(GetJobContract query, CancellationToken cancellationToken)
    {
        var contract = await readService.GetAsync(query.JobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        if (contract.CustomerAccountId != query.ActorAccountId && contract.ContractorAccountId != query.ActorAccountId)
        {
            return DomainErrors.JobContract.NotParticipant;
        }

        return contract.ForViewer(query.ActorAccountId);
    }
}

/// <summary>The caller's contracts, as customer or contractor.</summary>
public sealed record GetMyJobContracts(Guid AccountId, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<JobContractDto>>>, IPagedQuery;

public sealed class GetMyJobContractsValidator : AbstractValidator<GetMyJobContracts>
{
    public GetMyJobContractsValidator() => Include(new PagedQueryValidator());
}

public sealed class GetMyJobContractsHandler(IJobContractReadService readService)
    : IQueryHandler<GetMyJobContracts, ErrorOr<PagedResult<JobContractDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<JobContractDto>>> Handle(GetMyJobContracts query, CancellationToken cancellationToken)
    {
        var page = await readService.GetForAccountAsync(query.AccountId, query.Page, query.PageSize, cancellationToken);
        return page with { Items = page.Items.Select(c => c.ForViewer(query.AccountId)).ToList() };
    }
}

using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Finance.Queries;

/// <summary>
/// One money problem that needs an Admin (D-109). <paramref name="Kind"/> is <c>EscrowPayment</c> or <c>Payout</c>;
/// <paramref name="Operation"/> is the stuck operation (Authorize, Capture, Void, Refund, Payout).
/// </summary>
public sealed record PaymentIssueDto(
    string Kind,
    Guid Id,
    Guid EscrowPaymentId,
    Guid? PayoutId,
    Guid JobContractId,
    string Operation,
    string Status,
    decimal Amount,
    string? LastFailureCode,
    DateTime SinceUtc);

/// <summary>One audit row (D-110). Admin rows carry who did it; system rows have no Admin.</summary>
public sealed record PaymentAuditEntryDto(
    string Kind,
    string Operation,
    string IdempotencyKey,
    string Outcome,
    string? Reference,
    string? FailureCode,
    Guid? AdminAccountId,
    string? AdminEmail,
    string? Note,
    DateTime AtUtc);

/// <summary>Details of one escrow payment for the Admin (D-109). Unlike the parties' views, gateway references are shown.</summary>
public sealed record EscrowPaymentDetailsDto(
    Guid Id,
    Guid JobContractId,
    string ContractStatus,
    Guid CustomerAccountId,
    decimal Amount,
    string Status,
    bool NeedsAdmin,
    string? StuckOperation,
    string? StuckOperationKey,
    int AuthorizationAttempt,
    int GatewayRetryCount,
    string? AuthorizationReference,
    string? CaptureReference,
    string? VoidReference,
    string? RefundReference,
    string? LastFailureCode,
    DateTime? ConfirmationStartedAtUtc,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    Guid? PayoutId,
    PaymentAuditEntryDto? LastGatewayAnswer,
    IReadOnlyList<PaymentAuditEntryDto> GatewayCalls,
    IReadOnlyList<PaymentAuditEntryDto> AdminActions);

/// <summary>Details of one payout for the Admin (D-109).</summary>
public sealed record PayoutDetailsDto(
    Guid Id,
    Guid EscrowPaymentId,
    Guid JobContractId,
    Guid ContractorProfileId,
    decimal GrossAmount,
    decimal PlatformFeePercent,
    decimal PlatformFee,
    decimal NetAmount,
    string Status,
    bool NeedsAdmin,
    int Attempt,
    int RetryCount,
    string IdempotencyKey,
    string? GatewayReference,
    string? LastFailureCode,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? PaidOutAtUtc,
    PaymentAuditEntryDto? LastGatewayAnswer,
    IReadOnlyList<PaymentAuditEntryDto> GatewayCalls,
    IReadOnlyList<PaymentAuditEntryDto> AdminActions);

/// <summary>Read side of the Admin payment tools, implemented in Infrastructure (no tracking).</summary>
public interface IAdminPaymentReadService
{
    /// <summary>Escrow payments and payouts with NeedsAdmin, newest change first (D-109).</summary>
    Task<PagedResult<PaymentIssueDto>> GetIssuesAsync(int page, int pageSize, CancellationToken cancellationToken);

    Task<EscrowPaymentDetailsDto?> GetEscrowPaymentAsync(Guid escrowPaymentId, CancellationToken cancellationToken);

    Task<PayoutDetailsDto?> GetPayoutAsync(Guid payoutId, CancellationToken cancellationToken);
}

/// <summary>Read model "Payouts needing Admin" (spec section 11), with the escrow payments that need one too (D-109).</summary>
public sealed record GetPaymentIssues(int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<PaymentIssueDto>>>, IPagedQuery;

public sealed class GetPaymentIssuesValidator : AbstractValidator<GetPaymentIssues>
{
    public GetPaymentIssuesValidator() => Include(new PagedQueryValidator());
}

public sealed class GetPaymentIssuesHandler(IAdminPaymentReadService readService)
    : IQueryHandler<GetPaymentIssues, ErrorOr<PagedResult<PaymentIssueDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<PaymentIssueDto>>> Handle(GetPaymentIssues query, CancellationToken cancellationToken) =>
        await readService.GetIssuesAsync(query.Page, query.PageSize, cancellationToken);
}

public sealed record GetEscrowPaymentDetails(Guid EscrowPaymentId) : IQuery<ErrorOr<EscrowPaymentDetailsDto>>;

public sealed class GetEscrowPaymentDetailsHandler(IAdminPaymentReadService readService)
    : IQueryHandler<GetEscrowPaymentDetails, ErrorOr<EscrowPaymentDetailsDto>>
{
    public async ValueTask<ErrorOr<EscrowPaymentDetailsDto>> Handle(GetEscrowPaymentDetails query, CancellationToken cancellationToken) =>
        await readService.GetEscrowPaymentAsync(query.EscrowPaymentId, cancellationToken) is { } details
            ? details
            : DomainErrors.EscrowPayment.NotFound;
}

public sealed record GetPayoutDetails(Guid PayoutId) : IQuery<ErrorOr<PayoutDetailsDto>>;

public sealed class GetPayoutDetailsHandler(IAdminPaymentReadService readService)
    : IQueryHandler<GetPayoutDetails, ErrorOr<PayoutDetailsDto>>
{
    public async ValueTask<ErrorOr<PayoutDetailsDto>> Handle(GetPayoutDetails query, CancellationToken cancellationToken) =>
        await readService.GetPayoutAsync(query.PayoutId, cancellationToken) is { } details
            ? details
            : DomainErrors.Payout.NotFound;
}

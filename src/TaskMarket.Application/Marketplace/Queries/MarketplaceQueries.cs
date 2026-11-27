using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Marketplace.Queries;

public sealed record CategoryDto(int Id, string Name);

/// <summary>
/// A task. <see cref="Private"/> (full address and customer contact) is filled only for the customer who owns the task
/// and, after hire, for the hired contractor (D-053, D-055); everyone else sees the city only.
/// </summary>
public sealed record TaskDto(
    Guid Id,
    Guid CustomerAccountId,
    string Title,
    string? Description,
    int? CategoryId,
    string? CategoryName,
    string? City,
    DateTime? ScheduledDateUtc,
    decimal? Budget,
    IReadOnlyList<string> PhotoUrls,
    string Status,
    int BiddingRound,
    DateTime? BiddingEndsAtUtc,
    Guid? JobContractId,
    DateTime? CancelledAtUtc,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    TaskPrivateDetailsDto? Private)
{
    public TaskDto WithoutPrivateDetails() => this with { Private = null };
}

public sealed record TaskPrivateDetailsDto(
    string? Street,
    string? Building,
    string? AddressDetails,
    string CustomerFirstName,
    string CustomerLastName,
    string? CustomerPhoneNumber);

public sealed record NegotiationRoundDto(
    int Number, string Side, decimal Price, DateTime ProposedDateUtc, string? Note, DateTime SentAtUtc, bool IsRejected);

/// <summary>A direct offer (Kind = "DirectOffer") or a bid (Kind = "Bid") with its negotiation history.</summary>
public sealed record NegotiationDto(
    Guid Id,
    string Kind,
    Guid TaskId,
    string TaskTitle,
    string Status,
    Guid CustomerAccountId,
    string CustomerFirstName,
    string CustomerLastName,
    Guid ContractorProfileId,
    string ContractorDisplayName,
    decimal Price,
    DateTime ProposedDateUtc,
    string? Note,
    string LastOfferBy,
    int? BiddingRound,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    IReadOnlyList<NegotiationRoundDto> Rounds);

/// <summary>Rating: average of the customers' ratings, null without reviews (D-103).</summary>
public sealed record ContractorSummaryDto(
    Guid ContractorProfileId, string DisplayName, string City, IReadOnlyList<int> CategoryIds, decimal? Rating, int ReviewCount);

/// <summary>A job whose work was approved; <see cref="CompletedAtUtc"/> is the approval time (D-103).</summary>
public sealed record PastJobDto(Guid TaskId, string Title, DateTime CompletedAtUtc);

/// <summary>Rating (null without reviews), review count and up to 20 past jobs, newest first (D-103).</summary>
public sealed record ContractorPublicProfileDto(
    Guid ContractorProfileId,
    string DisplayName,
    string? Bio,
    string City,
    IReadOnlyList<int> CategoryIds,
    bool IsAvailable,
    decimal? Rating,
    int ReviewCount,
    IReadOnlyList<PastJobDto> PastJobs);

/// <summary>Read side of the Marketplace module, implemented in Infrastructure (no tracking, DTO projection).</summary>
public interface IMarketplaceReadService
{
    Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken);
    /// <summary>The task with its private details filled; callers decide who may see them.</summary>
    Task<TaskDto?> GetTaskAsync(Guid taskId, CancellationToken cancellationToken);

    /// <summary>The account of the contractor hired for the task, if any.</summary>
    Task<Guid?> GetHiredContractorAccountIdAsync(Guid taskId, CancellationToken cancellationToken);

    /// <summary>True if the account is the contractor of a direct offer, bid or contract on the task.</summary>
    Task<bool> IsContractorOnTaskAsync(Guid taskId, Guid accountId, CancellationToken cancellationToken);

    Task<PagedResult<TaskDto>> GetTasksOfCustomerAsync(Guid customerAccountId, int page, int pageSize, CancellationToken cancellationToken);

    Task<PagedResult<TaskDto>> GetOpenTasksAsync(
        int? categoryId, string? city, Guid excludeCustomerAccountId, int page, int pageSize, CancellationToken cancellationToken);

    Task<PagedResult<NegotiationDto>> GetNegotiationsOnTaskAsync(Guid taskId, int page, int pageSize, CancellationToken cancellationToken);
    Task<PagedResult<NegotiationDto>> GetDirectOffersOfContractorAsync(Guid contractorAccountId, int page, int pageSize, CancellationToken cancellationToken);
    Task<PagedResult<NegotiationDto>> GetBidsOfContractorAsync(Guid contractorAccountId, int page, int pageSize, CancellationToken cancellationToken);

    Task<PagedResult<ContractorSummaryDto>> GetAvailableContractorsAsync(
        int? categoryId, string? city, int page, int pageSize, CancellationToken cancellationToken);

    Task<ContractorPublicProfileDto?> GetContractorPublicProfileAsync(Guid contractorProfileId, CancellationToken cancellationToken);
}

/// <summary>Service categories (reference data).</summary>
public sealed record GetCategories : IQuery<ErrorOr<IReadOnlyList<CategoryDto>>>;

public sealed class GetCategoriesHandler(IMarketplaceReadService readService)
    : IQueryHandler<GetCategories, ErrorOr<IReadOnlyList<CategoryDto>>>
{
    public async ValueTask<ErrorOr<IReadOnlyList<CategoryDto>>> Handle(GetCategories query, CancellationToken cancellationToken) =>
        ErrorOrFactory.From(await readService.GetCategoriesAsync(cancellationToken));
}

/// <summary>The customer's own tasks.</summary>
public sealed record GetMyTasks(Guid CustomerAccountId, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<TaskDto>>>, IPagedQuery;

public sealed class GetMyTasksValidator : AbstractValidator<GetMyTasks>
{
    public GetMyTasksValidator() => Include(new PagedQueryValidator());
}

public sealed class GetMyTasksHandler(IMarketplaceReadService readService)
    : IQueryHandler<GetMyTasks, ErrorOr<PagedResult<TaskDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<TaskDto>>> Handle(GetMyTasks query, CancellationToken cancellationToken) =>
        await readService.GetTasksOfCustomerAsync(query.CustomerAccountId, query.Page, query.PageSize, cancellationToken);
}

/// <summary>One task: visible to its customer, to contractors involved with it, and to everyone while bidding is open.</summary>
public sealed record GetTask(Guid ActorAccountId, Guid TaskId) : IQuery<ErrorOr<TaskDto>>;

public sealed class GetTaskHandler(IMarketplaceReadService readService) : IQueryHandler<GetTask, ErrorOr<TaskDto>>
{
    public async ValueTask<ErrorOr<TaskDto>> Handle(GetTask query, CancellationToken cancellationToken)
    {
        var task = await readService.GetTaskAsync(query.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        if (task.CustomerAccountId == query.ActorAccountId)
        {
            return task;
        }

        // D-055 / D-053: the full address and the customer's phone only for the hired contractor.
        if (await readService.GetHiredContractorAccountIdAsync(task.Id, cancellationToken) == query.ActorAccountId)
        {
            return task;
        }

        var visible = task.Status == nameof(Domain.Marketplace.TaskItemStatus.Published)
            || await readService.IsContractorOnTaskAsync(task.Id, query.ActorAccountId, cancellationToken);
        return visible ? task.WithoutPrivateDetails() : DomainErrors.Task.NotVisible;
    }
}

/// <summary>Read model "Open tasks for bidding (by category and city)" (Contractor, before SubmitBid).</summary>
public sealed record GetOpenTasks(
    Guid ContractorAccountId, int? CategoryId, string? City, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<TaskDto>>>, IPagedQuery;

public sealed class GetOpenTasksValidator : AbstractValidator<GetOpenTasks>
{
    public GetOpenTasksValidator()
    {
        Include(new PagedQueryValidator());
        RuleFor(x => x.City).MaximumLength(100);
    }
}

public sealed class GetOpenTasksHandler(IMarketplaceReadService readService)
    : IQueryHandler<GetOpenTasks, ErrorOr<PagedResult<TaskDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<TaskDto>>> Handle(GetOpenTasks query, CancellationToken cancellationToken) =>
        await readService.GetOpenTasksAsync(query.CategoryId, query.City, query.ContractorAccountId, query.Page, query.PageSize,
            cancellationToken);
}

/// <summary>Read model "Offers and bids on my task" (Customer, before AcceptBid / SubmitCounterBid).</summary>
public sealed record GetOffersAndBidsOnTask(
    Guid CustomerAccountId, Guid TaskId, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<NegotiationDto>>>, IPagedQuery;

public sealed class GetOffersAndBidsOnTaskValidator : AbstractValidator<GetOffersAndBidsOnTask>
{
    public GetOffersAndBidsOnTaskValidator() => Include(new PagedQueryValidator());
}

public sealed class GetOffersAndBidsOnTaskHandler(IMarketplaceReadService readService)
    : IQueryHandler<GetOffersAndBidsOnTask, ErrorOr<PagedResult<NegotiationDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<NegotiationDto>>> Handle(
        GetOffersAndBidsOnTask query, CancellationToken cancellationToken)
    {
        var task = await readService.GetTaskAsync(query.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        if (task.CustomerAccountId != query.CustomerAccountId)
        {
            return DomainErrors.Task.NotOwner;
        }

        return await readService.GetNegotiationsOnTaskAsync(query.TaskId, query.Page, query.PageSize, cancellationToken);
    }
}

/// <summary>Read model "My offers" (Contractor).</summary>
public sealed record GetMyDirectOffers(Guid ContractorAccountId, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<NegotiationDto>>>, IPagedQuery;

public sealed class GetMyDirectOffersValidator : AbstractValidator<GetMyDirectOffers>
{
    public GetMyDirectOffersValidator() => Include(new PagedQueryValidator());
}

public sealed class GetMyDirectOffersHandler(IMarketplaceReadService readService)
    : IQueryHandler<GetMyDirectOffers, ErrorOr<PagedResult<NegotiationDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<NegotiationDto>>> Handle(GetMyDirectOffers query, CancellationToken cancellationToken) =>
        await readService.GetDirectOffersOfContractorAsync(query.ContractorAccountId, query.Page, query.PageSize, cancellationToken);
}

/// <summary>Read model "My bids" (Contractor).</summary>
public sealed record GetMyBids(Guid ContractorAccountId, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<NegotiationDto>>>, IPagedQuery;

public sealed class GetMyBidsValidator : AbstractValidator<GetMyBids>
{
    public GetMyBidsValidator() => Include(new PagedQueryValidator());
}

public sealed class GetMyBidsHandler(IMarketplaceReadService readService)
    : IQueryHandler<GetMyBids, ErrorOr<PagedResult<NegotiationDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<NegotiationDto>>> Handle(GetMyBids query, CancellationToken cancellationToken) =>
        await readService.GetBidsOfContractorAsync(query.ContractorAccountId, query.Page, query.PageSize, cancellationToken);
}

/// <summary>Read model "Available contractors by category and city (+ rating)" (Customer, before SendDirectOffer).</summary>
public sealed record GetAvailableContractors(int? CategoryId, string? City, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ErrorOr<PagedResult<ContractorSummaryDto>>>, IPagedQuery;

public sealed class GetAvailableContractorsValidator : AbstractValidator<GetAvailableContractors>
{
    public GetAvailableContractorsValidator()
    {
        Include(new PagedQueryValidator());
        RuleFor(x => x.City).MaximumLength(100);
    }
}

public sealed class GetAvailableContractorsHandler(IMarketplaceReadService readService)
    : IQueryHandler<GetAvailableContractors, ErrorOr<PagedResult<ContractorSummaryDto>>>
{
    public async ValueTask<ErrorOr<PagedResult<ContractorSummaryDto>>> Handle(
        GetAvailableContractors query, CancellationToken cancellationToken) =>
        await readService.GetAvailableContractorsAsync(query.CategoryId, query.City, query.Page, query.PageSize, cancellationToken);
}

/// <summary>Read model "Contractor public profile with rating and past jobs" (Customer).</summary>
public sealed record GetContractorPublicProfile(Guid ContractorProfileId) : IQuery<ErrorOr<ContractorPublicProfileDto>>;

public sealed class GetContractorPublicProfileHandler(IMarketplaceReadService readService)
    : IQueryHandler<GetContractorPublicProfile, ErrorOr<ContractorPublicProfileDto>>
{
    public async ValueTask<ErrorOr<ContractorPublicProfileDto>> Handle(
        GetContractorPublicProfile query, CancellationToken cancellationToken)
    {
        var profile = await readService.GetContractorPublicProfileAsync(query.ContractorProfileId, cancellationToken);
        return profile is null ? DomainErrors.ContractorProfile.NotFound : profile;
    }
}

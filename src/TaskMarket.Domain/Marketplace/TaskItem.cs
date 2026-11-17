using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Marketplace;

public enum TaskItemStatus
{
    Draft = 1,

    /// <summary>A direct offer is open for this task (D-035).</summary>
    OfferPending = 2,

    /// <summary>Open for public bidding.</summary>
    Published = 3,
    BiddingClosed = 4,
    Assigned = 5,
}

/// <summary>Editable details of a draft task. Category, city and date may be missing in a draft.</summary>
public sealed record TaskDetails(
    string Title,
    string? Description,
    int? CategoryId,
    string? City,
    DateTime? ScheduledDateUtc,
    IReadOnlyList<string> PhotoUrls);

/// <summary>
/// The "Task" aggregate of the spec (named TaskItem to avoid clashing with System.Threading.Tasks.Task).
/// Rows 1.1, 1.10, 1.11, 1.20, 1.21 (marked Assigned), 1.22.
/// </summary>
public sealed class TaskItem : AggregateRoot<Guid>
{
    /// <summary>D-037.</summary>
    public const int MaxPhotos = 10;

    private List<string> _photoUrls = [];

    public Guid CustomerAccountId { get; private set; }
    public string Title { get; private set; } = null!;
    public string? Description { get; private set; }
    public int? CategoryId { get; private set; }
    public string? City { get; private set; }
    public DateTime? ScheduledDateUtc { get; private set; }
    public IReadOnlyList<string> PhotoUrls => _photoUrls;
    public TaskItemStatus Status { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Incremented on every publish; bids and timers belong to one round.</summary>
    public int BiddingRound { get; private set; }

    public DateTime? BiddingEndsAtUtc { get; private set; }
    public DateTime? MatchedAtUtc { get; private set; }

    /// <summary>The open direct offer while <see cref="TaskItemStatus.OfferPending"/>.</summary>
    public Guid? CurrentDirectOfferId { get; private set; }

    public Guid? JobContractId { get; private set; }

    private TaskItem() { } // EF Core

    /// <summary>1.1 Customer CreateTaskDraft -> TaskDraftCreated.</summary>
    public static ErrorOr<TaskItem> CreateDraft(Guid customerAccountId, TaskDetails details, DateTime nowUtc)
    {
        var errors = ValidateDetails(details);
        if (errors.Count > 0)
        {
            return errors;
        }

        var task = new TaskItem
        {
            Id = Guid.NewGuid(),
            CustomerAccountId = customerAccountId,
            Status = TaskItemStatus.Draft,
            CreatedAtUtc = nowUtc,
        };
        task.Apply(details);
        task.AddDomainEvent(new TaskDraftCreated(task.Id, customerAccountId) { OccurredOnUtc = nowUtc });
        return task;
    }

    /// <summary>UpdateTaskDraft -> TaskDraftUpdated (D-036). Draft only.</summary>
    public ErrorOr<Success> UpdateDraft(TaskDetails details, DateTime nowUtc)
    {
        if (Status != TaskItemStatus.Draft)
        {
            return DomainErrors.Task.NotDraft;
        }

        var errors = ValidateDetails(details);
        if (errors.Count > 0)
        {
            return errors;
        }

        Apply(details);
        AddDomainEvent(new TaskDraftUpdated(Id) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// Part of 1.2 SendDirectOffer (D-035): the task leaves Draft while the direct offer is open.
    /// Only from Draft, with category, city and a future ScheduledDate. Raises no event of its own.
    /// </summary>
    public ErrorOr<Success> ReserveForDirectOffer(Guid directOfferId, DateTime nowUtc)
    {
        var ready = EnsureReadyToLeaveDraft(nowUtc);
        if (ready.IsError)
        {
            return ready.Errors;
        }

        Status = TaskItemStatus.OfferPending;
        CurrentDirectOfferId = directOfferId;
        return Result.Success;
    }

    /// <summary>1.10 Customer PublishTask -> TaskPublished. Only from Draft, with category, city and a future ScheduledDate.</summary>
    public ErrorOr<Success> Publish(TimeSpan biddingWindow, DateTime nowUtc)
    {
        var ready = EnsureReadyToLeaveDraft(nowUtc);
        if (ready.IsError)
        {
            return ready.Errors;
        }

        Status = TaskItemStatus.Published;
        BiddingRound++;
        BiddingEndsAtUtc = nowUtc + biddingWindow;
        MatchedAtUtc = null;
        CurrentDirectOfferId = null;
        AddDomainEvent(new TaskPublished(Id, CustomerAccountId, CategoryId!.Value, City!, BiddingRound, BiddingEndsAtUtc.Value)
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    /// <summary>
    /// 1.11 System MatchContractors -> TaskMatchedWithContractors.
    /// Does nothing if the task is no longer published in <paramref name="biddingRound"/> or was already matched.
    /// </summary>
    public ErrorOr<Success> RecordMatches(int biddingRound, IReadOnlyCollection<Guid> contractorProfileIds, DateTime nowUtc)
    {
        if (!IsBiddingOpen(biddingRound) || MatchedAtUtc is not null)
        {
            return Result.Success;
        }

        MatchedAtUtc = nowUtc;
        AddDomainEvent(new TaskMatchedWithContractors(Id, biddingRound, contractorProfileIds.Distinct().ToList())
        {
            OccurredOnUtc = nowUtc,
        });
        return Result.Success;
    }

    /// <summary>Guard for bid commands (D-038): task Published and the bid belongs to the current round.</summary>
    public ErrorOr<Success> EnsureOpenForBidding(int biddingRound) =>
        Status == TaskItemStatus.Assigned ? DomainErrors.Task.ContractorAlreadyHired
        : IsBiddingOpen(biddingRound) ? Result.Success
        : DomainErrors.Task.NotOpenForBidding;

    /// <summary>Guard for accepting a direct offer or its counter: refused if a contractor is already hired.</summary>
    public ErrorOr<Success> EnsureAwaitingDirectOffer(Guid directOfferId) =>
        Status == TaskItemStatus.Assigned ? DomainErrors.Task.ContractorAlreadyHired
        : Status == TaskItemStatus.OfferPending && CurrentDirectOfferId == directOfferId ? Result.Success
        : DomainErrors.Task.NotAwaitingThisOffer;

    /// <summary>
    /// 1.20 System CloseBidding -> BiddingClosed. Does nothing if the task is not published in <paramref name="biddingRound"/>
    /// any more, or if nobody was hired and the bidding window has not ended yet.
    /// </summary>
    public ErrorOr<Success> CloseBidding(int biddingRound, Guid? acceptedBidId, DateTime nowUtc)
    {
        if (!IsBiddingOpen(biddingRound))
        {
            return Result.Success;
        }

        if (acceptedBidId is null && nowUtc < BiddingEndsAtUtc)
        {
            return Result.Success;
        }

        Status = TaskItemStatus.BiddingClosed;
        AddDomainEvent(new BiddingClosed(Id, biddingRound, acceptedBidId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// Part of 1.21 System HireContractor: the task is marked Assigned (ContractorHired is raised by the JobContract).
    /// Refused if a contractor is already hired.
    /// </summary>
    public ErrorOr<Success> MarkAssigned(Guid jobContractId)
    {
        if (Status == TaskItemStatus.Assigned)
        {
            return DomainErrors.Task.ContractorAlreadyHired;
        }

        if (Status is not (TaskItemStatus.OfferPending or TaskItemStatus.Published or TaskItemStatus.BiddingClosed))
        {
            return DomainErrors.Task.NotOpenForHire;
        }

        Status = TaskItemStatus.Assigned;
        JobContractId = jobContractId;
        return Result.Success;
    }

    /// <summary>
    /// 1.22 System ReturnTaskToDraft -> TaskReturnedToDraft. Only when no active JobContract exists.
    /// Returns only for the cause it was sent for (D-041): the open direct offer <paramref name="directOfferId"/>,
    /// or the closed bidding round <paramref name="biddingRound"/>. Otherwise the state moved on and nothing happens.
    /// </summary>
    public ErrorOr<Success> ReturnToDraft(Guid? directOfferId, int? biddingRound, bool hasActiveContract, DateTime nowUtc)
    {
        var matchesOffer = directOfferId is not null
            && Status == TaskItemStatus.OfferPending && CurrentDirectOfferId == directOfferId;
        var matchesBidding = biddingRound is not null
            && Status == TaskItemStatus.BiddingClosed && BiddingRound == biddingRound;

        if (!matchesOffer && !matchesBidding)
        {
            return Result.Success;
        }

        if (hasActiveContract)
        {
            return DomainErrors.Task.HasActiveContract;
        }

        Status = TaskItemStatus.Draft;
        CurrentDirectOfferId = null;
        BiddingEndsAtUtc = null;
        AddDomainEvent(new TaskReturnedToDraft(Id) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    private bool IsBiddingOpen(int biddingRound) => Status == TaskItemStatus.Published && BiddingRound == biddingRound;

    private ErrorOr<Success> EnsureReadyToLeaveDraft(DateTime nowUtc)
    {
        if (Status != TaskItemStatus.Draft)
        {
            return DomainErrors.Task.NotDraft;
        }

        var errors = new List<Error>();
        if (CategoryId is null)
        {
            errors.Add(DomainErrors.Task.CategoryRequired);
        }

        if (string.IsNullOrWhiteSpace(City))
        {
            errors.Add(DomainErrors.Task.CityRequired);
        }

        if (ScheduledDateUtc is null)
        {
            errors.Add(DomainErrors.Task.ScheduledDateRequired);
        }
        else if (ScheduledDateUtc <= nowUtc)
        {
            errors.Add(DomainErrors.Task.ScheduledDateMustBeInFuture);
        }

        return errors.Count > 0 ? errors : Result.Success;
    }

    private void Apply(TaskDetails details)
    {
        Title = details.Title.Trim();
        Description = string.IsNullOrWhiteSpace(details.Description) ? null : details.Description.Trim();
        CategoryId = details.CategoryId;
        City = string.IsNullOrWhiteSpace(details.City) ? null : details.City.Trim();
        ScheduledDateUtc = details.ScheduledDateUtc;
        _photoUrls = details.PhotoUrls.Select(u => u.Trim()).ToList();
    }

    private static List<Error> ValidateDetails(TaskDetails details)
    {
        var errors = new List<Error>();
        if (string.IsNullOrWhiteSpace(details.Title))
        {
            errors.Add(DomainErrors.Task.TitleRequired);
        }

        if (details.PhotoUrls.Count > MaxPhotos)
        {
            errors.Add(DomainErrors.Task.TooManyPhotos);
        }

        if (details.PhotoUrls.Any(u => !IsHttpUrl(u)))
        {
            errors.Add(DomainErrors.Task.InvalidPhotoUrl);
        }

        return errors;
    }

    private static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}

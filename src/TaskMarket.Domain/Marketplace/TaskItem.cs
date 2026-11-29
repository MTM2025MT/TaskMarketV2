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

    /// <summary>Cancelled by the customer before anybody was hired (D-051). Terminal.</summary>
    Cancelled = 6,

    /// <summary>The hired contractor's work was approved (D-107, owner decision; not in spec section 7). Terminal.</summary>
    Completed = 7,

    /// <summary>
    /// 2.11 CloseTask: the contract ended after funding without approved work (D-116). The customer may repost it (2.12,
    /// back to Draft).
    /// </summary>
    Closed = 8,
}

/// <summary>
/// Editable details of a draft task. Category, city, address and date may be missing in a draft; they are required
/// to publish or send a direct offer. Budget is optional (D-056).
/// </summary>
public sealed record TaskDetails(
    string Title,
    string? Description,
    int? CategoryId,
    string? City,
    string? Street,
    string? Building,
    string? AddressDetails,
    DateTime? ScheduledDateUtc,
    decimal? Budget,
    IReadOnlyList<string> PhotoUrls);

/// <summary>
/// The "Task" aggregate of the spec (named TaskItem to avoid clashing with System.Threading.Tasks.Task).
/// Rows 1.1, 1.10, 1.11, 1.20, 1.21 (marked Assigned), 1.22, plus UpdateTaskDraft (D-036) and CancelTaskBeforeHire (D-051).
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

    /// <summary>Visible to everyone who can see the task.</summary>
    public string? City { get; private set; }

    /// <summary>Full address (D-055): visible only to the customer and, after hire, to the hired contractor.</summary>
    public string? Street { get; private set; }

    public string? Building { get; private set; }

    /// <summary>Optional extra address details (floor, apartment, entrance, ...).</summary>
    public string? AddressDetails { get; private set; }

    public DateTime? ScheduledDateUtc { get; private set; }

    /// <summary>Optional customer budget (D-056), shown to contractors when bidding.</summary>
    public decimal? Budget { get; private set; }

    public IReadOnlyList<string> PhotoUrls => _photoUrls;
    public TaskItemStatus Status { get; private set; }

    /// <summary>Incremented on every publish; bids and timers belong to one round.</summary>
    public int BiddingRound { get; private set; }

    public DateTime? BiddingEndsAtUtc { get; private set; }
    public DateTime? MatchedAtUtc { get; private set; }

    /// <summary>The open direct offer while <see cref="TaskItemStatus.OfferPending"/>.</summary>
    public Guid? CurrentDirectOfferId { get; private set; }

    public Guid? JobContractId { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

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
        };
        task.MarkCreated(nowUtc);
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
    /// Only from Draft, with category, city, full address and a future ScheduledDate. Raises no event of its own.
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
        Touch(nowUtc);
        return Result.Success;
    }

    /// <summary>
    /// 1.10 Customer PublishTask -> TaskPublished.
    /// Only from Draft, with category, city, full address and a future ScheduledDate.
    /// </summary>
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
    /// Part of 1.21 System HireContractor: the task is marked Assigned (ContractorHired is raised by the JobContract)
    /// and takes the agreed date, so task and contract always match (D-060). Refused if a contractor is already hired.
    /// </summary>
    public ErrorOr<Success> MarkAssigned(Guid jobContractId, DateTime agreedDateUtc, DateTime nowUtc)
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
        ScheduledDateUtc = agreedDateUtc;
        Touch(nowUtc);
        return Result.Success;
    }

    /// <summary>
    /// 1.22 System ReturnTaskToDraft -> TaskReturnedToDraft. Only when no active JobContract exists.
    /// Returns only for the cause it was sent for (D-041): the open direct offer <paramref name="directOfferId"/>,
    /// the closed bidding round <paramref name="biddingRound"/>, or the cancelled hire <paramref name="jobContractId"/>.
    /// Otherwise the state moved on and nothing happens.
    /// </summary>
    public ErrorOr<Success> ReturnToDraft(
        Guid? directOfferId, int? biddingRound, bool hasActiveContract, DateTime nowUtc, Guid? jobContractId = null)
    {
        var matchesOffer = directOfferId is not null
            && Status == TaskItemStatus.OfferPending && CurrentDirectOfferId == directOfferId;
        var matchesBidding = biddingRound is not null
            && Status == TaskItemStatus.BiddingClosed && BiddingRound == biddingRound;
        var matchesHire = jobContractId is not null
            && Status == TaskItemStatus.Assigned && JobContractId == jobContractId;

        if (!matchesOffer && !matchesBidding && !matchesHire)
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
        JobContractId = null;
        AddDomainEvent(new TaskReturnedToDraft(Id) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// System MarkTaskCompleted -> TaskCompleted (D-107, owner decision; not in spec section 7), sent by the policy on
    /// WorkApproved / WorkAutoApproved. Only an Assigned task whose contract is <paramref name="jobContractId"/> becomes
    /// Completed; otherwise (already Completed, or another contract) it does nothing (D-041).
    /// </summary>
    public ErrorOr<Success> MarkCompleted(Guid jobContractId, DateTime nowUtc)
    {
        if (Status != TaskItemStatus.Assigned || JobContractId != jobContractId)
        {
            return Result.Success;
        }

        Status = TaskItemStatus.Completed;
        CompletedAtUtc = nowUtc;
        AddDomainEvent(new TaskCompleted(Id, jobContractId, CustomerAccountId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// 2.11 System CloseTask -> TaskClosed (sent by P22, D-116). Only an Assigned task whose contract is
    /// <paramref name="jobContractId"/>; otherwise (already closed, another contract) it does nothing (D-041). The handler
    /// checks that the contract has ended without approved work.
    /// </summary>
    public ErrorOr<Success> Close(Guid jobContractId, DateTime nowUtc)
    {
        if (Status != TaskItemStatus.Assigned || JobContractId != jobContractId)
        {
            return Result.Success;
        }

        Status = TaskItemStatus.Closed;
        ClosedAtUtc = nowUtc;
        AddDomainEvent(new TaskClosed(Id, jobContractId, CustomerAccountId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// 2.12 Customer RepostTask -> TaskReposted (owner choice, D-116): a Closed task goes back to Draft, so the customer can
    /// set a new date and publish it or send a direct offer as usual. **Spec conflict:** 2.12 says TaskPublished.
    /// </summary>
    public ErrorOr<Success> Repost(DateTime nowUtc)
    {
        if (Status != TaskItemStatus.Closed)
        {
            return DomainErrors.Task.NotClosed;
        }

        Status = TaskItemStatus.Draft;
        JobContractId = null;
        CurrentDirectOfferId = null;
        BiddingEndsAtUtc = null;
        ClosedAtUtc = null;
        AddDomainEvent(new TaskReposted(Id, CustomerAccountId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }

    /// <summary>
    /// CancelTaskBeforeHire (D-051, not in spec section 7) -> TaskCancelledBeforeHire, status Cancelled.
    /// Only in Draft, OfferPending or Published. The handler ends the open direct offer and closes open bids
    /// in the same transaction, and passes the contractors affected by that, who are then notified (D-062).
    /// </summary>
    public ErrorOr<Success> CancelBeforeHire(IReadOnlyCollection<Guid> affectedContractorAccountIds, DateTime nowUtc)
    {
        if (Status is not (TaskItemStatus.Draft or TaskItemStatus.OfferPending or TaskItemStatus.Published))
        {
            return DomainErrors.Task.CannotCancel;
        }

        var previous = Status;
        var openOfferId = Status == TaskItemStatus.OfferPending ? CurrentDirectOfferId : null;
        Status = TaskItemStatus.Cancelled;
        CancelledAtUtc = nowUtc;
        CurrentDirectOfferId = null;
        AddDomainEvent(new TaskCancelledBeforeHire(Id, CustomerAccountId, previous.ToString(), openOfferId,
            affectedContractorAccountIds.Distinct().ToList())
        {
            OccurredOnUtc = nowUtc,
        });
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

        if (string.IsNullOrWhiteSpace(Street))
        {
            errors.Add(DomainErrors.Task.StreetRequired);
        }

        if (string.IsNullOrWhiteSpace(Building))
        {
            errors.Add(DomainErrors.Task.BuildingRequired);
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
        Description = Clean(details.Description);
        CategoryId = details.CategoryId;
        City = Clean(details.City);
        Street = Clean(details.Street);
        Building = Clean(details.Building);
        AddressDetails = Clean(details.AddressDetails);
        ScheduledDateUtc = details.ScheduledDateUtc;
        Budget = details.Budget;
        _photoUrls = details.PhotoUrls.Select(u => u.Trim()).ToList();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static List<Error> ValidateDetails(TaskDetails details)
    {
        var errors = new List<Error>();
        if (string.IsNullOrWhiteSpace(details.Title))
        {
            errors.Add(DomainErrors.Task.TitleRequired);
        }

        if (details.Budget is <= 0)
        {
            errors.Add(DomainErrors.Task.BudgetMustBePositive);
        }

        if (details.PhotoUrls.Count > MaxPhotos)
        {
            errors.Add(DomainErrors.Task.TooManyPhotos);
        }

        if (details.PhotoUrls.Any(u => !Urls.IsHttp(u)))
        {
            errors.Add(DomainErrors.Task.InvalidPhotoUrl);
        }

        return errors;
    }
}

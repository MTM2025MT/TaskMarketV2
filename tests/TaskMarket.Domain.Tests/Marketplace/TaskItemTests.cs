using TaskMarket.Domain.Common;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Domain.Tests.Marketplace;

/// <summary>Task rows 1.1, 1.10, 1.11, 1.20, 1.21, 1.22, D-035/D-036/D-041 and the Task rules of spec section 9.</summary>
public class TaskItemTests
{
    internal static readonly DateTime Now = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan BiddingWindow = TimeSpan.FromDays(3);
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly DateTime AgreedDate = Now.AddDays(9);

    internal static TaskDetails CompleteDetails(DateTime? scheduled = null) => new(
        "Fix leaking tap", "Kitchen tap drips", 1, "Springfield", "Main Street 1", "Block B", "Floor 2",
        scheduled ?? Now.AddDays(7), 150m, ["https://img.example/1.jpg"]);

    internal static TaskDetails Empty(string title) => new(title, null, null, null, null, null, null, null, null, []);

    internal static TaskItem Draft(TaskDetails? details = null)
    {
        var task = TaskItem.CreateDraft(CustomerId, details ?? CompleteDetails(), Now).Value;
        task.ClearDomainEvents();
        return task;
    }

    internal static TaskItem Published()
    {
        var task = Draft();
        task.Publish(BiddingWindow, Now);
        task.ClearDomainEvents();
        return task;
    }

    private static TaskItem OfferPending(Guid offerId)
    {
        var task = Draft();
        task.ReserveForDirectOffer(offerId, Now);
        return task;
    }

    // 1.1 Customer CreateTaskDraft -> TaskDraftCreated
    [Fact]
    public void Given_nothing_When_CreateTaskDraft_Then_TaskDraftCreated()
    {
        var result = TaskItem.CreateDraft(CustomerId, CompleteDetails(), Now);

        var task = result.Value;
        var evt = task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskDraftCreated>();
        evt.TaskId.ShouldBe(task.Id);
        evt.CustomerAccountId.ShouldBe(CustomerId);
        task.Status.ShouldBe(TaskItemStatus.Draft);
        task.PhotoUrls.ShouldBe(["https://img.example/1.jpg"]);
    }

    [Fact]
    public void Given_incomplete_details_When_CreateTaskDraft_Then_draft_is_allowed()
    {
        var result = TaskItem.CreateDraft(CustomerId, Empty("Paint fence"), Now);

        result.IsError.ShouldBeFalse();
        result.Value.CategoryId.ShouldBeNull();
    }

    [Fact]
    public void Given_no_title_or_bad_photos_When_CreateTaskDraft_Then_validation_errors()
    {
        var photos = Enumerable.Range(0, TaskItem.MaxPhotos + 1).Select(i => $"ftp://x/{i}").ToList();

        var result = TaskItem.CreateDraft(CustomerId, Empty(" ") with { PhotoUrls = photos, Budget = 0m }, Now);

        result.Errors.ShouldContain(DomainErrors.Task.TitleRequired);
        result.Errors.ShouldContain(DomainErrors.Task.TooManyPhotos);
        result.Errors.ShouldContain(DomainErrors.Task.InvalidPhotoUrl);
        result.Errors.ShouldContain(DomainErrors.Task.BudgetMustBePositive);
    }

    // D-036 UpdateTaskDraft -> TaskDraftUpdated
    [Fact]
    public void Given_draft_When_UpdateTaskDraft_Then_TaskDraftUpdated()
    {
        var task = Draft();

        var result = task.UpdateDraft(CompleteDetails(Now.AddDays(10)) with { Title = "New title" }, Now);

        result.IsError.ShouldBeFalse();
        task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskDraftUpdated>();
        task.Title.ShouldBe("New title");
        task.ScheduledDateUtc.ShouldBe(Now.AddDays(10));
    }

    [Fact]
    public void Given_published_task_When_UpdateTaskDraft_Then_NotDraft()
    {
        var task = Published();

        task.UpdateDraft(CompleteDetails(), Now).FirstError.ShouldBe(DomainErrors.Task.NotDraft);
        task.DomainEvents.ShouldBeEmpty();
    }

    // 1.10 Customer PublishTask -> TaskPublished
    [Fact]
    public void Given_complete_draft_When_PublishTask_Then_TaskPublished()
    {
        var task = Draft();

        var result = task.Publish(BiddingWindow, Now);

        result.IsError.ShouldBeFalse();
        var evt = task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskPublished>();
        evt.BiddingRound.ShouldBe(1);
        evt.BiddingEndsAtUtc.ShouldBe(Now + BiddingWindow);
        evt.CategoryId.ShouldBe(1);
        evt.City.ShouldBe("Springfield");
        task.Status.ShouldBe(TaskItemStatus.Published);
    }

    // Rule: PublishTask and SendDirectOffer only from Draft, with category, city and a future ScheduledDate.
    [Fact]
    public void Given_draft_without_category_city_or_date_When_PublishTask_Then_validation_errors()
    {
        var task = Draft(Empty("Paint") with { City = " " });

        var result = task.Publish(BiddingWindow, Now);

        result.Errors.ShouldContain(DomainErrors.Task.CategoryRequired);
        result.Errors.ShouldContain(DomainErrors.Task.CityRequired);
        result.Errors.ShouldContain(DomainErrors.Task.ScheduledDateRequired);
        result.Errors.ShouldContain(DomainErrors.Task.StreetRequired);
        result.Errors.ShouldContain(DomainErrors.Task.BuildingRequired);
        task.Status.ShouldBe(TaskItemStatus.Draft);
    }

    [Fact]
    public void Given_draft_with_past_date_When_PublishTask_Then_ScheduledDateMustBeInFuture()
    {
        var task = Draft(CompleteDetails(Now.AddMinutes(-1)));

        task.Publish(BiddingWindow, Now).FirstError.ShouldBe(DomainErrors.Task.ScheduledDateMustBeInFuture);
    }

    [Fact]
    public void Given_published_task_When_PublishTask_Then_NotDraft()
    {
        Published().Publish(BiddingWindow, Now).FirstError.ShouldBe(DomainErrors.Task.NotDraft);
    }

    // D-035: SendDirectOffer reserves the task; PublishTask is refused while a direct offer is open.
    [Fact]
    public void Given_draft_When_ReserveForDirectOffer_Then_OfferPending_without_event()
    {
        var task = Draft();
        var offerId = Guid.NewGuid();

        task.ReserveForDirectOffer(offerId, Now).IsError.ShouldBeFalse();

        task.Status.ShouldBe(TaskItemStatus.OfferPending);
        task.CurrentDirectOfferId.ShouldBe(offerId);
        task.DomainEvents.ShouldBeEmpty();
        task.Publish(BiddingWindow, Now).FirstError.ShouldBe(DomainErrors.Task.NotDraft);
        task.ReserveForDirectOffer(Guid.NewGuid(), Now).FirstError.ShouldBe(DomainErrors.Task.NotDraft);
    }

    [Fact]
    public void Given_incomplete_draft_When_ReserveForDirectOffer_Then_validation_errors()
    {
        var task = Draft(CompleteDetails() with { ScheduledDateUtc = null });

        task.ReserveForDirectOffer(Guid.NewGuid(), Now).FirstError.ShouldBe(DomainErrors.Task.ScheduledDateRequired);
    }

    // 1.11 System MatchContractors -> TaskMatchedWithContractors
    [Fact]
    public void Given_published_task_When_MatchContractors_Then_TaskMatchedWithContractors()
    {
        var task = Published();
        var contractors = new[] { Guid.NewGuid(), Guid.NewGuid() };

        task.RecordMatches(1, contractors, Now);

        var evt = task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskMatchedWithContractors>();
        evt.ContractorProfileIds.ShouldBe(contractors);
        evt.BiddingRound.ShouldBe(1);
    }

    [Fact]
    public void Given_already_matched_or_other_round_When_MatchContractors_Then_nothing_happens()
    {
        var task = Published();
        task.RecordMatches(1, [Guid.NewGuid()], Now);
        task.ClearDomainEvents();

        task.RecordMatches(1, [Guid.NewGuid()], Now).IsError.ShouldBeFalse();
        task.RecordMatches(2, [Guid.NewGuid()], Now).IsError.ShouldBeFalse();

        task.DomainEvents.ShouldBeEmpty();
    }

    // 1.20 System CloseBidding -> BiddingClosed
    [Fact]
    public void Given_bidding_window_ended_and_no_hire_When_CloseBidding_Then_BiddingClosed_without_bid()
    {
        var task = Published();

        task.CloseBidding(1, null, Now + BiddingWindow);

        var evt = task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<BiddingClosed>();
        evt.AcceptedBidId.ShouldBeNull();
        task.Status.ShouldBe(TaskItemStatus.BiddingClosed);
    }

    [Fact]
    public void Given_accepted_bid_When_CloseBidding_before_window_end_Then_BiddingClosed_with_bid()
    {
        var task = Published();
        var bidId = Guid.NewGuid();

        task.CloseBidding(1, bidId, Now.AddHours(1));

        task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<BiddingClosed>().AcceptedBidId.ShouldBe(bidId);
    }

    // Timer: state moved on -> do nothing
    [Fact]
    public void Given_window_not_ended_and_no_hire_When_CloseBidding_Then_nothing_happens()
    {
        var task = Published();

        task.CloseBidding(1, null, Now.AddDays(1)).IsError.ShouldBeFalse();

        task.DomainEvents.ShouldBeEmpty();
        task.Status.ShouldBe(TaskItemStatus.Published);
    }

    [Fact]
    public void Given_old_round_or_closed_task_When_CloseBidding_Then_nothing_happens()
    {
        var task = Published();

        task.CloseBidding(0, null, Now.AddDays(5)).IsError.ShouldBeFalse();
        task.DomainEvents.ShouldBeEmpty();

        task.CloseBidding(1, null, Now.AddDays(5));
        task.ClearDomainEvents();
        task.CloseBidding(1, null, Now.AddDays(6)).IsError.ShouldBeFalse();
        task.DomainEvents.ShouldBeEmpty();
    }

    // 1.21 HireContractor: task marked Assigned
    [Fact]
    public void Given_open_task_When_MarkAssigned_Then_Assigned()
    {
        var task = Published();
        var contractId = Guid.NewGuid();

        task.MarkAssigned(contractId, AgreedDate, Now).IsError.ShouldBeFalse();

        task.Status.ShouldBe(TaskItemStatus.Assigned);
        task.JobContractId.ShouldBe(contractId);
    }

    // Rule: accepting an offer or bid is refused if a contractor is already hired.
    [Fact]
    public void Given_assigned_task_When_hiring_or_accepting_again_Then_ContractorAlreadyHired()
    {
        var offerId = Guid.NewGuid();
        var task = OfferPending(offerId);
        task.MarkAssigned(Guid.NewGuid(), AgreedDate, Now);

        task.MarkAssigned(Guid.NewGuid(), AgreedDate, Now).FirstError.ShouldBe(DomainErrors.Task.ContractorAlreadyHired);
        task.EnsureAwaitingDirectOffer(offerId).FirstError.ShouldBe(DomainErrors.Task.ContractorAlreadyHired);
        task.EnsureOpenForBidding(task.BiddingRound).FirstError.ShouldBe(DomainErrors.Task.ContractorAlreadyHired);
    }

    [Fact]
    public void Given_draft_When_MarkAssigned_Then_NotOpenForHire()
    {
        Draft().MarkAssigned(Guid.NewGuid(), AgreedDate, Now).FirstError.ShouldBe(DomainErrors.Task.NotOpenForHire);
    }

    // D-038: bid commands need the task Published in the bid's round.
    [Fact]
    public void Given_task_states_When_EnsureOpenForBidding_Then_only_current_published_round_is_open()
    {
        var task = Published();

        task.EnsureOpenForBidding(1).IsError.ShouldBeFalse();
        task.EnsureOpenForBidding(2).FirstError.ShouldBe(DomainErrors.Task.NotOpenForBidding);
        Draft().EnsureOpenForBidding(0).FirstError.ShouldBe(DomainErrors.Task.NotOpenForBidding);
    }

    [Fact]
    public void Given_offer_pending_When_EnsureAwaitingDirectOffer_for_another_offer_Then_NotAwaitingThisOffer()
    {
        var task = OfferPending(Guid.NewGuid());

        task.EnsureAwaitingDirectOffer(Guid.NewGuid()).FirstError.ShouldBe(DomainErrors.Task.NotAwaitingThisOffer);
    }

    // 1.22 System ReturnTaskToDraft -> TaskReturnedToDraft
    [Fact]
    public void Given_offer_pending_When_ReturnTaskToDraft_for_that_offer_Then_TaskReturnedToDraft()
    {
        var offerId = Guid.NewGuid();
        var task = OfferPending(offerId);

        task.ReturnToDraft(offerId, null, hasActiveContract: false, Now).IsError.ShouldBeFalse();

        task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskReturnedToDraft>();
        task.Status.ShouldBe(TaskItemStatus.Draft);
        task.CurrentDirectOfferId.ShouldBeNull();
    }

    [Fact]
    public void Given_bidding_closed_without_hire_When_ReturnTaskToDraft_Then_draft_can_be_published_again()
    {
        var task = Published();
        task.CloseBidding(1, null, Now + BiddingWindow);
        task.ClearDomainEvents();

        task.ReturnToDraft(null, 1, hasActiveContract: false, Now + BiddingWindow);

        task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskReturnedToDraft>();
        task.Publish(BiddingWindow, Now + BiddingWindow).IsError.ShouldBeFalse();
        task.BiddingRound.ShouldBe(2);
    }

    // D-041: a stale ReturnTaskToDraft (old offer, old round, already assigned) does nothing.
    [Fact]
    public void Given_state_moved_on_When_ReturnTaskToDraft_Then_nothing_happens()
    {
        var task = OfferPending(Guid.NewGuid());

        task.ReturnToDraft(Guid.NewGuid(), null, false, Now).IsError.ShouldBeFalse();
        task.ReturnToDraft(null, 1, false, Now).IsError.ShouldBeFalse();
        task.MarkAssigned(Guid.NewGuid(), AgreedDate, Now);
        task.ReturnToDraft(task.CurrentDirectOfferId, null, true, Now).IsError.ShouldBeFalse();

        task.DomainEvents.ShouldBeEmpty();
        task.Status.ShouldBe(TaskItemStatus.Assigned);
    }

    // Rule: ReturnTaskToDraft only when no active JobContract exists.
    [Fact]
    public void Given_active_contract_When_ReturnTaskToDraft_Then_HasActiveContract()
    {
        var offerId = Guid.NewGuid();
        var task = OfferPending(offerId);

        task.ReturnToDraft(offerId, null, hasActiveContract: true, Now).FirstError.ShouldBe(DomainErrors.Task.HasActiveContract);
        task.Status.ShouldBe(TaskItemStatus.OfferPending);
    }

    // P9 on HireCancelled (row 2.3, D-045): the task returns for that contract only.
    [Fact]
    public void Given_assigned_task_When_ReturnTaskToDraft_for_its_cancelled_contract_Then_TaskReturnedToDraft()
    {
        var contractId = Guid.NewGuid();
        var task = Published();
        task.MarkAssigned(contractId, AgreedDate, Now);

        task.ReturnToDraft(null, null, hasActiveContract: false, Now, contractId).IsError.ShouldBeFalse();

        task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskReturnedToDraft>();
        task.Status.ShouldBe(TaskItemStatus.Draft);
        task.JobContractId.ShouldBeNull();
        task.ScheduledDateUtc.ShouldBe(AgreedDate);
    }

    [Fact]
    public void Given_assigned_task_When_ReturnTaskToDraft_for_another_contract_Then_nothing_happens()
    {
        var contractId = Guid.NewGuid();
        var task = Published();
        task.MarkAssigned(contractId, AgreedDate, Now);

        task.ReturnToDraft(null, null, hasActiveContract: false, Now, Guid.NewGuid()).IsError.ShouldBeFalse();

        task.DomainEvents.ShouldBeEmpty();
        task.Status.ShouldBe(TaskItemStatus.Assigned);
        task.JobContractId.ShouldBe(contractId);
    }

    [Fact]
    public void Given_assigned_task_with_active_contract_When_ReturnTaskToDraft_Then_HasActiveContract()
    {
        var contractId = Guid.NewGuid();
        var task = Published();
        task.MarkAssigned(contractId, AgreedDate, Now);

        task.ReturnToDraft(null, null, hasActiveContract: true, Now, contractId)
            .FirstError.ShouldBe(DomainErrors.Task.HasActiveContract);
        task.Status.ShouldBe(TaskItemStatus.Assigned);
    }

    // D-055: the full address is required to leave the draft.
    [Fact]
    public void Given_draft_without_street_or_building_When_SendDirectOffer_Then_validation_errors()
    {
        var task = Draft(CompleteDetails() with { Street = " ", Building = null, AddressDetails = null });

        var result = task.ReserveForDirectOffer(Guid.NewGuid(), Now);

        result.Errors.ShouldContain(DomainErrors.Task.StreetRequired);
        result.Errors.ShouldContain(DomainErrors.Task.BuildingRequired);
    }

    [Fact]
    public void Given_details_When_CreateTaskDraft_Then_address_and_budget_are_stored_and_details_are_optional()
    {
        var task = Draft(CompleteDetails() with { AddressDetails = " ", Budget = null });

        task.Street.ShouldBe("Main Street 1");
        task.Building.ShouldBe("Block B");
        task.AddressDetails.ShouldBeNull();
        task.Budget.ShouldBeNull();
        task.Publish(BiddingWindow, Now).IsError.ShouldBeFalse();
    }

    // D-051 CancelTaskBeforeHire -> TaskCancelledBeforeHire
    [Fact]
    public void Given_draft_or_published_task_When_CancelTaskBeforeHire_Then_TaskCancelledBeforeHire()
    {
        foreach (var task in new[] { Draft(), Published() })
        {
            var previous = task.Status;

            task.CancelBeforeHire([], Now.AddHours(1)).IsError.ShouldBeFalse();

            var evt = task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskCancelledBeforeHire>();
            evt.PreviousStatus.ShouldBe(previous.ToString());
            evt.EndedDirectOfferId.ShouldBeNull();
            task.Status.ShouldBe(TaskItemStatus.Cancelled);
            task.CancelledAtUtc.ShouldBe(Now.AddHours(1));
        }
    }

    [Fact]
    public void Given_offer_pending_When_CancelTaskBeforeHire_Then_event_names_the_open_offer()
    {
        var offerId = Guid.NewGuid();
        var task = OfferPending(offerId);

        task.CancelBeforeHire([], Now);

        task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskCancelledBeforeHire>().EndedDirectOfferId.ShouldBe(offerId);
        task.CurrentDirectOfferId.ShouldBeNull();
    }

    [Fact]
    public void Given_assigned_bidding_closed_or_cancelled_task_When_CancelTaskBeforeHire_Then_CannotCancel()
    {
        var assigned = Published();
        assigned.MarkAssigned(Guid.NewGuid(), AgreedDate, Now);
        var closed = Published();
        closed.CloseBidding(1, null, Now + BiddingWindow);
        var cancelled = Draft();
        cancelled.CancelBeforeHire([], Now);

        assigned.CancelBeforeHire([], Now).FirstError.ShouldBe(DomainErrors.Task.CannotCancel);
        closed.CancelBeforeHire([], Now).FirstError.ShouldBe(DomainErrors.Task.CannotCancel);
        cancelled.CancelBeforeHire([], Now).FirstError.ShouldBe(DomainErrors.Task.CannotCancel);
    }

    [Fact]
    public void Given_cancelled_task_When_any_command_Then_refused_or_nothing_happens()
    {
        var task = Published();
        task.CancelBeforeHire([], Now);
        task.ClearDomainEvents();

        task.Publish(BiddingWindow, Now).FirstError.ShouldBe(DomainErrors.Task.NotDraft);
        task.UpdateDraft(CompleteDetails(), Now).FirstError.ShouldBe(DomainErrors.Task.NotDraft);
        task.EnsureOpenForBidding(1).FirstError.ShouldBe(DomainErrors.Task.NotOpenForBidding);
        task.MarkAssigned(Guid.NewGuid(), AgreedDate, Now).FirstError.ShouldBe(DomainErrors.Task.NotOpenForHire);
        task.CloseBidding(1, null, Now.AddDays(5)).IsError.ShouldBeFalse();
        task.DomainEvents.ShouldBeEmpty();
    }

    // D-058: CreatedAtUtc / UpdatedAtUtc, also for changes without an event of their own.
    [Fact]
    public void Given_task_When_it_changes_Then_UpdatedAtUtc_moves()
    {
        var task = Draft();
        task.CreatedAtUtc.ShouldBe(Now);

        task.ReserveForDirectOffer(Guid.NewGuid(), Now.AddMinutes(5));
        task.UpdatedAtUtc.ShouldBe(Now.AddMinutes(5));

        task.MarkAssigned(Guid.NewGuid(), AgreedDate, Now.AddMinutes(9));
        task.UpdatedAtUtc.ShouldBe(Now.AddMinutes(9));
        task.CreatedAtUtc.ShouldBe(Now);
    }

    // D-060: the task takes the agreed date when the contractor is hired.
    [Fact]
    public void Given_open_task_When_MarkAssigned_Then_ScheduledDateUtc_becomes_the_agreed_date()
    {
        var task = Published();
        task.ScheduledDateUtc.ShouldNotBe(AgreedDate);

        task.MarkAssigned(Guid.NewGuid(), AgreedDate, Now).IsError.ShouldBeFalse();

        task.ScheduledDateUtc.ShouldBe(AgreedDate);
    }

    [Fact]
    public void Given_refused_MarkAssigned_Then_ScheduledDateUtc_does_not_change()
    {
        var task = Draft();
        var original = task.ScheduledDateUtc;

        task.MarkAssigned(Guid.NewGuid(), AgreedDate, Now).IsError.ShouldBeTrue();

        task.ScheduledDateUtc.ShouldBe(original);
    }

    // D-062: the event names each affected contractor once.
    [Fact]
    public void Given_affected_contractors_When_CancelTaskBeforeHire_Then_event_lists_each_once()
    {
        var task = Published();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        task.CancelBeforeHire([first, second, first], Now);

        task.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<TaskCancelledBeforeHire>()
            .AffectedContractorAccountIds.ShouldBe([first, second], ignoreOrder: true);
    }
}

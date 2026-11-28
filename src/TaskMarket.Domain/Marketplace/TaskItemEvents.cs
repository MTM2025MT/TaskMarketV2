using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Marketplace;

/// <summary>1.1 CreateTaskDraft.</summary>
public sealed record TaskDraftCreated(Guid TaskId, Guid CustomerAccountId) : DomainEvent;

/// <summary>UpdateTaskDraft (D-036, not in spec section 7).</summary>
public sealed record TaskDraftUpdated(Guid TaskId) : DomainEvent;

/// <summary>1.10 PublishTask (triggers P5, P6).</summary>
public sealed record TaskPublished(
    Guid TaskId,
    Guid CustomerAccountId,
    int CategoryId,
    string City,
    int BiddingRound,
    DateTime BiddingEndsAtUtc) : DomainEvent;

/// <summary>1.11 MatchContractors: the matched contractors are notified.</summary>
public sealed record TaskMatchedWithContractors(
    Guid TaskId,
    int BiddingRound,
    IReadOnlyList<Guid> ContractorProfileIds) : DomainEvent;

/// <summary>
/// 1.20 CloseBidding. <see cref="AcceptedBidId"/> is null when nobody was hired (then P9 returns the task to draft).
/// </summary>
public sealed record BiddingClosed(Guid TaskId, int BiddingRound, Guid? AcceptedBidId) : DomainEvent;

/// <summary>MarkTaskCompleted (D-107, owner decision; not in spec section 7): the work of its contract was approved.</summary>
public sealed record TaskCompleted(Guid TaskId, Guid JobContractId, Guid CustomerAccountId) : DomainEvent;

/// <summary>1.22 ReturnTaskToDraft.</summary>
public sealed record TaskReturnedToDraft(Guid TaskId) : DomainEvent;

/// <summary>
/// CancelTaskBeforeHire (D-051, not in spec section 7). <see cref="PreviousStatus"/> is Draft, OfferPending or Published;
/// <see cref="EndedDirectOfferId"/> is the direct offer that was open, if any;
/// <see cref="AffectedContractorAccountIds"/> are the contractors whose open offer or bid was ended or closed (D-062).
/// </summary>
public sealed record TaskCancelledBeforeHire(
    Guid TaskId,
    Guid CustomerAccountId,
    string PreviousStatus,
    Guid? EndedDirectOfferId,
    IReadOnlyList<Guid> AffectedContractorAccountIds) : DomainEvent;

/// <summary>2.11 CloseTask (D-116): the contract ended without approved work; the customer may repost the task.</summary>
public sealed record TaskClosed(Guid TaskId, Guid JobContractId, Guid CustomerAccountId) : DomainEvent;

/// <summary>2.12 RepostTask (owner choice, D-116): the closed task is a draft again. **Spec conflict:** 2.12 says TaskPublished.</summary>
public sealed record TaskReposted(Guid TaskId, Guid CustomerAccountId) : DomainEvent;

using ErrorOr;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Application.Marketplace.Commands;

// System commands: sent by policies only, never exposed as endpoints. Each one re-checks the state and does nothing
// if it has moved on (D-041), so running it twice is harmless.

/// <summary>1.11 System MatchContractors -> TaskMatchedWithContractors (sent by P5).</summary>
public sealed record MatchContractors(Guid TaskId, int BiddingRound) : ICommand<ErrorOr<Success>>;

/// <summary>1.19 System RejectOtherBids -> BidRejected for each other bid (sent by P8).</summary>
public sealed record RejectOtherBids(Guid TaskId, Guid AcceptedBidId) : ICommand<ErrorOr<Success>>;

/// <summary>1.20 System CloseBidding -> BiddingClosed (sent by the P6 timer and by P8).</summary>
public sealed record CloseBidding(Guid TaskId, int BiddingRound) : ICommand<ErrorOr<Success>>;

/// <summary>
/// 1.22 System ReturnTaskToDraft -> TaskReturnedToDraft (sent by P9). Carries its cause: the direct offer that ended,
/// the bidding round that closed without a hire, or the job contract whose hire was cancelled.
/// </summary>
public sealed record ReturnTaskToDraft(Guid TaskId, Guid? DirectOfferId, int? BiddingRound, Guid? JobContractId = null)
    : ICommand<ErrorOr<Success>>;

public sealed class MatchContractorsHandler(
    ITaskRepository tasks,
    IContractorMatcher matcher,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<MatchContractors, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(MatchContractors command, CancellationToken cancellationToken)
    {
        var task = await tasks.GetByIdAsync(command.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        var stillToMatch = task.Status == TaskItemStatus.Published
            && task.BiddingRound == command.BiddingRound
            && task.MatchedAtUtc is null;
        if (!stillToMatch)
        {
            return Result.Success;
        }

        var contractors = await matcher.FindAvailableAsync(
            task.CategoryId!.Value, task.City!, task.CustomerAccountId, cancellationToken);
        var result = task.RecordMatches(command.BiddingRound, contractors.ToList(), clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

public sealed class RejectOtherBidsHandler(
    IBidRepository bids,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<RejectOtherBids, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(RejectOtherBids command, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        foreach (var bid in await bids.GetByTaskAsync(command.TaskId, cancellationToken))
        {
            if (bid.Id != command.AcceptedBidId)
            {
                bid.Reject(now); // no-op for bids that are already closed
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

public sealed class CloseBiddingHandler(
    ITaskRepository tasks,
    IBidRepository bids,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<CloseBidding, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(CloseBidding command, CancellationToken cancellationToken)
    {
        var task = await tasks.GetByIdAsync(command.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        var acceptedBidId = await bids.GetAcceptedBidIdAsync(task.Id, command.BiddingRound, cancellationToken);
        var result = task.CloseBidding(command.BiddingRound, acceptedBidId, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

public sealed class ReturnTaskToDraftHandler(
    ITaskRepository tasks,
    IJobContractRepository contracts,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<ReturnTaskToDraft, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(ReturnTaskToDraft command, CancellationToken cancellationToken)
    {
        var task = await tasks.GetByIdAsync(command.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        var hasActiveContract = await contracts.HasActiveForTaskAsync(task.Id, cancellationToken);
        var result = task.ReturnToDraft(
            command.DirectOfferId, command.BiddingRound, hasActiveContract, clock.UtcNow, command.JobContractId);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

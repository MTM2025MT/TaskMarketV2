using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Application.Marketplace.Policies;

/// <summary>
/// P4 (timer): if a direct offer gets no response within OfferResponseTimeout, expire it.
/// DirectOfferSent -> ExpireDirectOffer at sent time + OfferResponseTimeout. The command re-checks the offer when it fires.
/// </summary>
public sealed class ExpireDirectOfferPolicy(IJobScheduler scheduler, IOptions<MarketplaceOptions> options)
    : IDomainEventHandler<DirectOfferSent>
{
    public Task Handle(DirectOfferSent domainEvent, CancellationToken cancellationToken)
    {
        scheduler.Schedule(new ExpireDirectOffer(domainEvent.DirectOfferId),
            domainEvent.OccurredOnUtc + options.Value.OfferResponseTimeout);
        return Task.CompletedTask;
    }
}

/// <summary>P5: When a task is published, match it with available contractors and notify them. TaskPublished -> MatchContractors.</summary>
public sealed class MatchContractorsPolicy(ISender sender) : IDomainEventHandler<TaskPublished>
{
    public async Task Handle(TaskPublished domainEvent, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new MatchContractors(domainEvent.TaskId, domainEvent.BiddingRound), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(MatchContractorsPolicy));
    }
}

/// <summary>
/// P6 (timer): when the bidding window ends, close bidding.
/// TaskPublished -> CloseBidding at BiddingEndsAtUtc. The command re-checks the task when it fires.
/// </summary>
public sealed class CloseBiddingPolicy(IJobScheduler scheduler) : IDomainEventHandler<TaskPublished>
{
    public Task Handle(TaskPublished domainEvent, CancellationToken cancellationToken)
    {
        scheduler.Schedule(new CloseBidding(domainEvent.TaskId, domainEvent.BiddingRound), domainEvent.BiddingEndsAtUtc);
        return Task.CompletedTask;
    }
}

/// <summary>
/// P8: When a bid is accepted, reject the other bids and close bidding.
/// BidAccepted, CounterBidAccepted -> RejectOtherBids, CloseBidding.
/// </summary>
public sealed class RejectOtherBidsPolicy(ISender sender)
    : IDomainEventHandler<BidAccepted>, IDomainEventHandler<CounterBidAccepted>
{
    public Task Handle(BidAccepted domainEvent, CancellationToken cancellationToken) =>
        Run(domainEvent.TaskId, domainEvent.BidId, domainEvent.BiddingRound, cancellationToken);

    public Task Handle(CounterBidAccepted domainEvent, CancellationToken cancellationToken) =>
        Run(domainEvent.TaskId, domainEvent.BidId, domainEvent.BiddingRound, cancellationToken);

    private async Task Run(Guid taskId, Guid acceptedBidId, int biddingRound, CancellationToken cancellationToken)
    {
        var rejected = await sender.Send(new RejectOtherBids(taskId, acceptedBidId), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(rejected, nameof(RejectOtherBidsPolicy));

        var closed = await sender.Send(new CloseBidding(taskId, biddingRound), cancellationToken);
        PolicyCommandFailedException.ThrowIfError(closed, nameof(RejectOtherBidsPolicy));
    }
}

/// <summary>
/// P9: When a task is left without a contractor, return it to draft.
/// DirectOfferDeclined, DirectOfferExpired, DirectOfferNegotiationEnded, BiddingClosed (no hire), HireCancelled
/// -> ReturnTaskToDraft.
/// </summary>
public sealed class ReturnTaskToDraftPolicy(ISender sender)
    : IDomainEventHandler<DirectOfferDeclined>,
      IDomainEventHandler<DirectOfferExpired>,
      IDomainEventHandler<DirectOfferNegotiationEnded>,
      IDomainEventHandler<BiddingClosed>,
      IDomainEventHandler<HireCancelled>
{
    public Task Handle(HireCancelled domainEvent, CancellationToken cancellationToken) =>
        Send(new ReturnTaskToDraft(domainEvent.TaskId, null, null, domainEvent.JobContractId), cancellationToken);

    public Task Handle(DirectOfferDeclined domainEvent, CancellationToken cancellationToken) =>
        Send(new ReturnTaskToDraft(domainEvent.TaskId, domainEvent.DirectOfferId, null), cancellationToken);

    public Task Handle(DirectOfferExpired domainEvent, CancellationToken cancellationToken) =>
        Send(new ReturnTaskToDraft(domainEvent.TaskId, domainEvent.DirectOfferId, null), cancellationToken);

    public Task Handle(DirectOfferNegotiationEnded domainEvent, CancellationToken cancellationToken) =>
        Send(new ReturnTaskToDraft(domainEvent.TaskId, domainEvent.DirectOfferId, null), cancellationToken);

    public Task Handle(BiddingClosed domainEvent, CancellationToken cancellationToken) =>
        domainEvent.AcceptedBidId is null
            ? Send(new ReturnTaskToDraft(domainEvent.TaskId, null, domainEvent.BiddingRound), cancellationToken)
            : Task.CompletedTask;

    private async Task Send(ReturnTaskToDraft command, CancellationToken cancellationToken)
    {
        var result = await sender.Send(command, cancellationToken);
        PolicyCommandFailedException.ThrowIfError(result, nameof(ReturnTaskToDraftPolicy));
    }
}

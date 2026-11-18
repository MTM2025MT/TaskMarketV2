using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Application.Marketplace.Commands;

/// <summary>
/// Customer CancelTaskBeforeHire -> TaskCancelledBeforeHire, status Cancelled (D-051, not in spec section 7).
/// Only in Draft, OfferPending or Published. In the same transaction the open direct offer is ended
/// (DirectOfferNegotiationEnded, by the customer) and every open bid is closed (BidRejected).
/// Refused while an accepted offer or bid is waiting to be hired. The affected contractors are notified (D-062).
/// </summary>
public sealed record CancelTaskBeforeHire(Guid CustomerAccountId, Guid TaskId) : ICommand<ErrorOr<Success>>;

public sealed class CancelTaskBeforeHireValidator : AbstractValidator<CancelTaskBeforeHire>
{
    public CancelTaskBeforeHireValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        RuleFor(x => x.TaskId).NotEmpty();
    }
}

public sealed class CancelTaskBeforeHireHandler(
    ITaskRepository tasks,
    IDirectOfferRepository offers,
    IBidRepository bids,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<CancelTaskBeforeHire, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(CancelTaskBeforeHire command, CancellationToken cancellationToken)
    {
        var task = await tasks.GetByIdAsync(command.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        if (task.CustomerAccountId != command.CustomerAccountId)
        {
            return DomainErrors.Task.NotOwner;
        }

        var now = clock.UtcNow;
        DirectOffer? openOffer = null;
        if (task.Status == TaskItemStatus.OfferPending && task.CurrentDirectOfferId is { } offerId)
        {
            openOffer = await offers.GetByIdAsync(offerId, cancellationToken);
            if (openOffer?.Status == DirectOfferStatus.Accepted)
            {
                return DomainErrors.Task.AgreementPending;
            }
        }

        var taskBids = await bids.GetByTaskAsync(task.Id, cancellationToken);
        if (task.Status == TaskItemStatus.Published
            && taskBids.Any(b => b.BiddingRound == task.BiddingRound && b.Status == BidStatus.Accepted))
        {
            return DomainErrors.Task.AgreementPending;
        }

        var openBids = taskBids.Where(b => !b.IsClosed).ToList();
        var affectedContractors = openBids.Select(b => b.ContractorAccountId).ToList();
        if (openOffer is { IsClosed: false })
        {
            affectedContractors.Add(openOffer.ContractorAccountId);
        }

        var cancelled = task.CancelBeforeHire(affectedContractors, now);
        if (cancelled.IsError)
        {
            return cancelled.Errors;
        }

        if (openOffer is { IsClosed: false })
        {
            openOffer.EndNegotiation(NegotiationSide.Customer, now);
        }

        foreach (var bid in openBids)
        {
            bid.Reject(now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

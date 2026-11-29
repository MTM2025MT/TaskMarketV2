using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Application.Marketplace.Commands;

/// <summary>1.12 Contractor SubmitBid -> BidSubmitted (triggers P3).</summary>
public sealed record SubmitBid(
    Guid ContractorAccountId, Guid TaskId, decimal Price, DateTime ProposedDateUtc, string? Note = null)
    : ICommand<ErrorOr<SubmitBidResult>>;

public sealed record SubmitBidResult(Guid BidId);

/// <summary>1.13 Contractor WithdrawBid -> BidWithdrawn.</summary>
public sealed record WithdrawBid(Guid ActorAccountId, Guid BidId) : ICommand<ErrorOr<Success>>;

/// <summary>1.14 Customer or Contractor SubmitCounterBid -> CounterBidSubmitted.</summary>
public sealed record SubmitCounterBid(
    Guid ActorAccountId, Guid BidId, decimal Price, DateTime ProposedDateUtc, string? Note = null)
    : ICommand<ErrorOr<Success>>;

/// <summary>1.15 AcceptCounterBid (the side that did not send the last offer) -> CounterBidAccepted (triggers P7, P8).</summary>
public sealed record AcceptCounterBid(Guid ActorAccountId, Guid BidId) : ICommand<ErrorOr<Success>>;

/// <summary>1.16 RejectCounterBid (the side that did not send the last offer) -> CounterBidRejected.</summary>
public sealed record RejectCounterBid(Guid ActorAccountId, Guid BidId) : ICommand<ErrorOr<Success>>;

/// <summary>1.17 Customer or Contractor EndBidNegotiation -> BidNegotiationEnded (this bid only).</summary>
public sealed record EndBidNegotiation(Guid ActorAccountId, Guid BidId) : ICommand<ErrorOr<Success>>;

/// <summary>1.18 Customer AcceptBid -> BidAccepted (triggers P7, P8).</summary>
public sealed record AcceptBid(Guid ActorAccountId, Guid BidId) : ICommand<ErrorOr<Success>>;

public sealed class SubmitBidValidator : AbstractValidator<SubmitBid>
{
    public SubmitBidValidator()
    {
        RuleFor(x => x.ContractorAccountId).NotEmpty();
        RuleFor(x => x.TaskId).NotEmpty();
        RuleFor(x => x.Note).MaximumLength(Negotiation.MaxNoteLength);
    }
}

public sealed class SubmitCounterBidValidator : AbstractValidator<SubmitCounterBid>
{
    public SubmitCounterBidValidator()
    {
        RuleFor(x => x.ActorAccountId).NotEmpty();
        RuleFor(x => x.BidId).NotEmpty();
        RuleFor(x => x.Note).MaximumLength(Negotiation.MaxNoteLength);
    }
}

public sealed class SubmitBidHandler(
    ITaskRepository tasks,
    IBidRepository bids,
    IContractorProfileRepository profiles,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<SubmitBid, ErrorOr<SubmitBidResult>>
{
    public async ValueTask<ErrorOr<SubmitBidResult>> Handle(SubmitBid command, CancellationToken cancellationToken)
    {
        var profile = await profiles.GetByUserAccountIdAsync(command.ContractorAccountId, cancellationToken);
        if (profile is null)
        {
            return DomainErrors.ContractorProfile.NotFound;
        }

        if (!profile.IsAvailableForMatching)
        {
            return DomainErrors.ContractorProfile.NotAvailable;
        }

        var task = await tasks.GetByIdAsync(command.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        var open = task.EnsureOpenForBidding(task.BiddingRound);
        if (open.IsError)
        {
            return open.Errors;
        }

        if (await bids.HasOpenBidAsync(task.Id, profile.Id, cancellationToken))
        {
            return DomainErrors.Bid.OpenBidExists;
        }

        var submitted = Bid.Submit(task.Id, task.BiddingRound, task.CustomerAccountId, profile.Id, profile.UserAccountId,
            command.Price, command.ProposedDateUtc, command.Note, clock.UtcNow);
        if (submitted.IsError)
        {
            return submitted.Errors;
        }

        bids.Add(submitted.Value);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new SubmitBidResult(submitted.Value.Id);
    }
}

/// <summary>
/// Shared load-and-authorize logic for the user commands on a bid. Every bid command needs the task to be
/// Published in the bid's bidding round (D-038), which also refuses acceptance once a contractor is hired.
/// </summary>
public abstract class BidActionHandler<TCommand>(
    IBidRepository bids,
    ITaskRepository tasks,
    IContractorProfileRepository profiles,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<TCommand, ErrorOr<Success>>
    where TCommand : ICommand<ErrorOr<Success>>
{
    protected abstract Guid ActorOf(TCommand command);

    protected abstract Guid BidIdOf(TCommand command);

    /// <summary>Null = either side may act.</summary>
    protected virtual NegotiationSide? RequiredSide => null;

    /// <summary>Accepting creates a hire, so it is refused for a suspended contractor (D-125).</summary>
    protected virtual bool AcceptsAgreement => false;

    protected abstract ErrorOr<Success> Act(TCommand command, Bid bid, NegotiationSide side, DateTime nowUtc);

    public async ValueTask<ErrorOr<Success>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        var bid = await bids.GetByIdAsync(BidIdOf(command), cancellationToken);
        if (bid is null)
        {
            return DomainErrors.Bid.NotFound;
        }

        var side = bid.SideOf(ActorOf(command));
        if (side is null || (RequiredSide is { } required && side != required))
        {
            return DomainErrors.Bid.NotParticipant;
        }

        var task = await tasks.GetByIdAsync(bid.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        var open = task.EnsureOpenForBidding(bid.BiddingRound);
        if (open.IsError)
        {
            return open.Errors;
        }

        if (AcceptsAgreement && await profiles.GetByIdAsync(bid.ContractorProfileId, cancellationToken) is { IsSuspended: true })
        {
            return DomainErrors.ContractorProfile.Suspended;
        }

        var result = Act(command, bid, side.Value, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

public sealed class WithdrawBidHandler(IBidRepository bids, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : BidActionHandler<WithdrawBid>(bids, tasks, profiles, unitOfWork, clock)
{
    protected override NegotiationSide? RequiredSide => NegotiationSide.Contractor;

    protected override Guid ActorOf(WithdrawBid command) => command.ActorAccountId;

    protected override Guid BidIdOf(WithdrawBid command) => command.BidId;

    protected override ErrorOr<Success> Act(WithdrawBid command, Bid bid, NegotiationSide side, DateTime nowUtc) =>
        bid.Withdraw(nowUtc);
}

public sealed class SubmitCounterBidHandler(IBidRepository bids, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : BidActionHandler<SubmitCounterBid>(bids, tasks, profiles, unitOfWork, clock)
{
    protected override Guid ActorOf(SubmitCounterBid command) => command.ActorAccountId;

    protected override Guid BidIdOf(SubmitCounterBid command) => command.BidId;

    protected override ErrorOr<Success> Act(SubmitCounterBid command, Bid bid, NegotiationSide side, DateTime nowUtc) =>
        bid.SubmitCounter(side, command.Price, command.ProposedDateUtc, command.Note, nowUtc);
}

public sealed class AcceptCounterBidHandler(IBidRepository bids, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : BidActionHandler<AcceptCounterBid>(bids, tasks, profiles, unitOfWork, clock)
{
    protected override bool AcceptsAgreement => true;

    protected override Guid ActorOf(AcceptCounterBid command) => command.ActorAccountId;

    protected override Guid BidIdOf(AcceptCounterBid command) => command.BidId;

    protected override ErrorOr<Success> Act(AcceptCounterBid command, Bid bid, NegotiationSide side, DateTime nowUtc) =>
        bid.AcceptCounter(side, nowUtc);
}

public sealed class RejectCounterBidHandler(IBidRepository bids, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : BidActionHandler<RejectCounterBid>(bids, tasks, profiles, unitOfWork, clock)
{
    protected override Guid ActorOf(RejectCounterBid command) => command.ActorAccountId;

    protected override Guid BidIdOf(RejectCounterBid command) => command.BidId;

    protected override ErrorOr<Success> Act(RejectCounterBid command, Bid bid, NegotiationSide side, DateTime nowUtc) =>
        bid.RejectCounter(side, nowUtc);
}

public sealed class EndBidNegotiationHandler(IBidRepository bids, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : BidActionHandler<EndBidNegotiation>(bids, tasks, profiles, unitOfWork, clock)
{
    protected override Guid ActorOf(EndBidNegotiation command) => command.ActorAccountId;

    protected override Guid BidIdOf(EndBidNegotiation command) => command.BidId;

    protected override ErrorOr<Success> Act(EndBidNegotiation command, Bid bid, NegotiationSide side, DateTime nowUtc) =>
        bid.EndNegotiation(side, nowUtc);
}

public sealed class AcceptBidHandler(IBidRepository bids, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : BidActionHandler<AcceptBid>(bids, tasks, profiles, unitOfWork, clock)
{
    protected override bool AcceptsAgreement => true;

    protected override NegotiationSide? RequiredSide => NegotiationSide.Customer;

    protected override Guid ActorOf(AcceptBid command) => command.ActorAccountId;

    protected override Guid BidIdOf(AcceptBid command) => command.BidId;

    protected override ErrorOr<Success> Act(AcceptBid command, Bid bid, NegotiationSide side, DateTime nowUtc) =>
        bid.Accept(nowUtc);
}

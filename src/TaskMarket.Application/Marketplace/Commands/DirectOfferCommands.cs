using ErrorOr;
using FluentValidation;
using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Identity.Abstractions;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Application.Marketplace.Commands;

/// <summary>1.2 Customer SendDirectOffer -> DirectOfferSent (triggers P3, P4). Also reserves the task (D-035).</summary>
public sealed record SendDirectOffer(
    Guid CustomerAccountId,
    Guid TaskId,
    Guid ContractorProfileId,
    decimal Price,
    DateTime ProposedDateUtc,
    string? Note = null) : ICommand<ErrorOr<SendDirectOfferResult>>;

public sealed record SendDirectOfferResult(Guid DirectOfferId);

/// <summary>1.3 Contractor AcceptDirectOffer -> DirectOfferAccepted (triggers P7).</summary>
public sealed record AcceptDirectOffer(Guid ActorAccountId, Guid DirectOfferId) : ICommand<ErrorOr<Success>>;

/// <summary>1.4 Contractor DeclineDirectOffer -> DirectOfferDeclined (triggers P9).</summary>
public sealed record DeclineDirectOffer(Guid ActorAccountId, Guid DirectOfferId) : ICommand<ErrorOr<Success>>;

/// <summary>1.5 System ExpireDirectOffer -> DirectOfferExpired (triggers P9). Sent by the P4 timer.</summary>
public sealed record ExpireDirectOffer(Guid DirectOfferId) : ICommand<ErrorOr<Success>>;

/// <summary>1.6 Customer or Contractor SubmitCounterOffer -> CounterOfferSubmitted.</summary>
public sealed record SubmitCounterOffer(
    Guid ActorAccountId, Guid DirectOfferId, decimal Price, DateTime ProposedDateUtc, string? Note = null)
    : ICommand<ErrorOr<Success>>;

/// <summary>1.7 AcceptCounterOffer (the side that did not send the last offer) -> CounterOfferAccepted (triggers P7).</summary>
public sealed record AcceptCounterOffer(Guid ActorAccountId, Guid DirectOfferId) : ICommand<ErrorOr<Success>>;

/// <summary>1.8 RejectCounterOffer (the side that did not send the last offer) -> CounterOfferRejected.</summary>
public sealed record RejectCounterOffer(Guid ActorAccountId, Guid DirectOfferId) : ICommand<ErrorOr<Success>>;

/// <summary>1.9 Customer or Contractor EndDirectOfferNegotiation -> DirectOfferNegotiationEnded (triggers P9).</summary>
public sealed record EndDirectOfferNegotiation(Guid ActorAccountId, Guid DirectOfferId) : ICommand<ErrorOr<Success>>;

public sealed class SendDirectOfferValidator : AbstractValidator<SendDirectOffer>
{
    public SendDirectOfferValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        RuleFor(x => x.TaskId).NotEmpty();
        RuleFor(x => x.ContractorProfileId).NotEmpty();
        RuleFor(x => x.Note).MaximumLength(Negotiation.MaxNoteLength);
    }
}

public sealed class SubmitCounterOfferValidator : AbstractValidator<SubmitCounterOffer>
{
    public SubmitCounterOfferValidator()
    {
        RuleFor(x => x.ActorAccountId).NotEmpty();
        RuleFor(x => x.DirectOfferId).NotEmpty();
        RuleFor(x => x.Note).MaximumLength(Negotiation.MaxNoteLength);
    }
}

public sealed class SendDirectOfferHandler(
    ITaskRepository tasks,
    IDirectOfferRepository offers,
    IContractorProfileRepository profiles,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<SendDirectOffer, ErrorOr<SendDirectOfferResult>>
{
    public async ValueTask<ErrorOr<SendDirectOfferResult>> Handle(SendDirectOffer command, CancellationToken cancellationToken)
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

        var profile = await profiles.GetByIdAsync(command.ContractorProfileId, cancellationToken);
        if (profile is null)
        {
            return DomainErrors.ContractorProfile.NotFound;
        }

        if (!profile.IsAvailableForMatching)
        {
            return DomainErrors.ContractorProfile.NotAvailable;
        }

        var now = clock.UtcNow;
        var sent = DirectOffer.Send(task.Id, task.CustomerAccountId, profile.Id, profile.UserAccountId,
            command.Price, command.ProposedDateUtc, command.Note, now);
        if (sent.IsError)
        {
            return sent.Errors;
        }

        var reserved = task.ReserveForDirectOffer(sent.Value.Id, now);
        if (reserved.IsError)
        {
            return reserved.Errors;
        }

        offers.Add(sent.Value);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new SendDirectOfferResult(sent.Value.Id);
    }
}

/// <summary>Shared load-and-authorize logic for the user commands on a direct offer.</summary>
public abstract class DirectOfferActionHandler<TCommand>(
    IDirectOfferRepository offers,
    ITaskRepository tasks,
    IContractorProfileRepository profiles,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<TCommand, ErrorOr<Success>>
    where TCommand : ICommand<ErrorOr<Success>>
{
    protected abstract Guid ActorOf(TCommand command);

    protected abstract Guid OfferIdOf(TCommand command);

    /// <summary>Null = either side may act.</summary>
    protected virtual NegotiationSide? RequiredSide => null;

    /// <summary>Accepting is refused if a contractor is already hired (spec section 9).</summary>
    protected virtual bool AcceptsAgreement => false;

    protected abstract ErrorOr<Success> Act(TCommand command, DirectOffer offer, NegotiationSide side, DateTime nowUtc);

    public async ValueTask<ErrorOr<Success>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        var offer = await offers.GetByIdAsync(OfferIdOf(command), cancellationToken);
        if (offer is null)
        {
            return DomainErrors.DirectOffer.NotFound;
        }

        var side = offer.SideOf(ActorOf(command));
        if (side is null || (RequiredSide is { } required && side != required))
        {
            return DomainErrors.DirectOffer.NotParticipant;
        }

        if (AcceptsAgreement)
        {
            var task = await tasks.GetByIdAsync(offer.TaskId, cancellationToken);
            if (task is null)
            {
                return DomainErrors.Task.NotFound;
            }

            var open = task.EnsureAwaitingDirectOffer(offer.Id);
            if (open.IsError)
            {
                return open.Errors;
            }

            // D-125: a suspended contractor takes no new work, so no offer with him can be accepted.
            if (await profiles.GetByIdAsync(offer.ContractorProfileId, cancellationToken) is { IsSuspended: true })
            {
                return DomainErrors.ContractorProfile.Suspended;
            }
        }

        var result = Act(command, offer, side.Value, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

public sealed class AcceptDirectOfferHandler(IDirectOfferRepository offers, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : DirectOfferActionHandler<AcceptDirectOffer>(offers, tasks, profiles, unitOfWork, clock)
{
    protected override NegotiationSide? RequiredSide => NegotiationSide.Contractor;

    protected override bool AcceptsAgreement => true;

    protected override Guid ActorOf(AcceptDirectOffer command) => command.ActorAccountId;

    protected override Guid OfferIdOf(AcceptDirectOffer command) => command.DirectOfferId;

    protected override ErrorOr<Success> Act(AcceptDirectOffer command, DirectOffer offer, NegotiationSide side, DateTime nowUtc) =>
        offer.Accept(nowUtc);
}

public sealed class DeclineDirectOfferHandler(IDirectOfferRepository offers, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : DirectOfferActionHandler<DeclineDirectOffer>(offers, tasks, profiles, unitOfWork, clock)
{
    protected override NegotiationSide? RequiredSide => NegotiationSide.Contractor;

    protected override Guid ActorOf(DeclineDirectOffer command) => command.ActorAccountId;

    protected override Guid OfferIdOf(DeclineDirectOffer command) => command.DirectOfferId;

    protected override ErrorOr<Success> Act(DeclineDirectOffer command, DirectOffer offer, NegotiationSide side, DateTime nowUtc) =>
        offer.Decline(nowUtc);
}

public sealed class SubmitCounterOfferHandler(IDirectOfferRepository offers, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : DirectOfferActionHandler<SubmitCounterOffer>(offers, tasks, profiles, unitOfWork, clock)
{
    protected override Guid ActorOf(SubmitCounterOffer command) => command.ActorAccountId;

    protected override Guid OfferIdOf(SubmitCounterOffer command) => command.DirectOfferId;

    protected override ErrorOr<Success> Act(SubmitCounterOffer command, DirectOffer offer, NegotiationSide side, DateTime nowUtc) =>
        offer.SubmitCounter(side, command.Price, command.ProposedDateUtc, command.Note, nowUtc);
}

public sealed class AcceptCounterOfferHandler(IDirectOfferRepository offers, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : DirectOfferActionHandler<AcceptCounterOffer>(offers, tasks, profiles, unitOfWork, clock)
{
    protected override bool AcceptsAgreement => true;

    protected override Guid ActorOf(AcceptCounterOffer command) => command.ActorAccountId;

    protected override Guid OfferIdOf(AcceptCounterOffer command) => command.DirectOfferId;

    protected override ErrorOr<Success> Act(AcceptCounterOffer command, DirectOffer offer, NegotiationSide side, DateTime nowUtc) =>
        offer.AcceptCounter(side, nowUtc);
}

public sealed class RejectCounterOfferHandler(IDirectOfferRepository offers, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : DirectOfferActionHandler<RejectCounterOffer>(offers, tasks, profiles, unitOfWork, clock)
{
    protected override Guid ActorOf(RejectCounterOffer command) => command.ActorAccountId;

    protected override Guid OfferIdOf(RejectCounterOffer command) => command.DirectOfferId;

    protected override ErrorOr<Success> Act(RejectCounterOffer command, DirectOffer offer, NegotiationSide side, DateTime nowUtc) =>
        offer.RejectCounter(side, nowUtc);
}

public sealed class EndDirectOfferNegotiationHandler(IDirectOfferRepository offers, ITaskRepository tasks, IContractorProfileRepository profiles, IUnitOfWork unitOfWork, IClock clock)
    : DirectOfferActionHandler<EndDirectOfferNegotiation>(offers, tasks, profiles, unitOfWork, clock)
{
    protected override Guid ActorOf(EndDirectOfferNegotiation command) => command.ActorAccountId;

    protected override Guid OfferIdOf(EndDirectOfferNegotiation command) => command.DirectOfferId;

    protected override ErrorOr<Success> Act(EndDirectOfferNegotiation command, DirectOffer offer, NegotiationSide side, DateTime nowUtc) =>
        offer.EndNegotiation(side, nowUtc);
}

/// <summary>Re-checks the offer when the P4 timer fires; does nothing if the state has moved on.</summary>
public sealed class ExpireDirectOfferHandler(
    IDirectOfferRepository offers,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options) : ICommandHandler<ExpireDirectOffer, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(ExpireDirectOffer command, CancellationToken cancellationToken)
    {
        var offer = await offers.GetByIdAsync(command.DirectOfferId, cancellationToken);
        if (offer is null)
        {
            return DomainErrors.DirectOffer.NotFound;
        }

        var result = offer.Expire(options.Value.OfferResponseTimeout, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

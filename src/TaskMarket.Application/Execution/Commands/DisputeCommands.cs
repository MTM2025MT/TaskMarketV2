using ErrorOr;
using FluentValidation;
using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Execution.Commands;

/// <summary>
/// 2.18 Customer RejectWork -> WorkRejected (triggers P17 and P22 at the window end). Only the contract's customer, only in
/// WorkCompleted. The auto-approve timer then does nothing (owner rule 2, D-120); a race with it is ordered by rowversion (item I).
/// </summary>
public sealed record RejectWork(Guid CustomerAccountId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed record RaiseDisputeResult(Guid DisputeTicketId);

/// <summary>
/// 2.19 Customer or Contractor RaiseDispute -> DisputeRaised (triggers P18). Owner rule 4 (D-121): either side, one per contract
/// ever, from WorkCompleted or from WorkRejected before the window ends. The contract is marked Disputed in the same transaction,
/// under the contract's payment lock, so the P17 refund and approval can never slip in between (items J, K).
/// </summary>
public sealed record RaiseDispute(Guid ActorAccountId, Guid JobContractId, string Text, IReadOnlyList<string>? EvidenceUrls)
    : ICommand<ErrorOr<RaiseDisputeResult>>;

/// <summary>AddDisputeEvidence (D-121, not in spec section 7): either side adds text and URLs while the dispute is open.</summary>
public sealed record AddDisputeEvidence(Guid ActorAccountId, Guid DisputeTicketId, string Text, IReadOnlyList<string>? EvidenceUrls)
    : ICommand<ErrorOr<Success>>;

/// <summary>
/// 2.21 System MarkContractDisputed -> ContractMarkedDisputed (sent by P18). RaiseDispute already did it (D-121), so this does
/// nothing unless an older dispute was raised without it.
/// </summary>
public sealed record MarkContractDisputed(Guid JobContractId, Guid DisputeTicketId) : ICommand<ErrorOr<Success>>;

/// <summary>
/// 2.22 Admin ResolveDispute -> DisputeResolvedForContractor / ForCustomer / WithSplit (owner rule 5, D-122). The contract takes
/// the ruling in the same transaction. Two Admins at the same moment: the rowversion lets one win (item L).
/// </summary>
public sealed record ResolveDispute(
    Guid AdminAccountId, Guid DisputeTicketId, DisputeOutcome Outcome, int? ContractorPercent, string Note)
    : ICommand<ErrorOr<Success>>;

public sealed class RaiseDisputeValidator : AbstractValidator<RaiseDispute>
{
    public RaiseDisputeValidator()
    {
        RuleFor(x => x.ActorAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
    }
}

public sealed class ResolveDisputeValidator : AbstractValidator<ResolveDispute>
{
    public ResolveDisputeValidator()
    {
        RuleFor(x => x.AdminAccountId).NotEmpty();
        RuleFor(x => x.DisputeTicketId).NotEmpty();
        RuleFor(x => x.Outcome).IsInEnum();
        RuleFor(x => x.Note).NotEmpty().MaximumLength(DisputeTicket.MaxNoteLength);
    }
}

public sealed class RejectWorkHandler(
    IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock, IOptions<MarketplaceOptions> options)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<RejectWork, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(RejectWork command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, c => IsCustomer(c, command.CustomerAccountId),
            c => c.RejectWork(options.Value.DisputeWindowAfterRejection, clock.UtcNow), cancellationToken);
}

public sealed class RaiseDisputeHandler(
    IJobContractRepository contracts,
    IDisputeTicketRepository disputes,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<RaiseDispute, ErrorOr<RaiseDisputeResult>>
{
    public async ValueTask<ErrorOr<RaiseDisputeResult>> Handle(RaiseDispute command, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginExclusiveTransactionAsync(
            PaymentLocks.ForContract(command.JobContractId), cancellationToken);

        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        if (command.ActorAccountId != contract.CustomerAccountId && command.ActorAccountId != contract.ContractorAccountId)
        {
            return DomainErrors.JobContract.NotParticipant;
        }

        if (await disputes.GetByJobContractIdAsync(contract.Id, cancellationToken) is not null)
        {
            return DomainErrors.Dispute.AlreadyExists;
        }

        var now = clock.UtcNow;
        var allowed = contract.EnsureCanBeDisputed(now);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        var raised = DisputeTicket.Raise(contract, command.ActorAccountId, command.Text, command.EvidenceUrls, now);
        if (raised.IsError)
        {
            return raised.Errors;
        }

        var marked = contract.MarkDisputed(raised.Value.Id, now);
        if (marked.IsError)
        {
            return marked.Errors;
        }

        disputes.Add(raised.Value);
        await unitOfWork.SaveChangesAsync(cancellationToken); // unique index: a second dispute at the same moment → 409 (item L)
        await transaction.CommitAsync(cancellationToken);
        return new RaiseDisputeResult(raised.Value.Id);
    }
}

public sealed class AddDisputeEvidenceHandler(IDisputeTicketRepository disputes, IUnitOfWork unitOfWork, IClock clock)
    : ICommandHandler<AddDisputeEvidence, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(AddDisputeEvidence command, CancellationToken cancellationToken)
    {
        var ticket = await disputes.GetByIdAsync(command.DisputeTicketId, cancellationToken);
        if (ticket is null)
        {
            return DomainErrors.Dispute.NotFound;
        }

        var added = ticket.AddEvidence(command.ActorAccountId, command.Text, command.EvidenceUrls, clock.UtcNow);
        if (added.IsError)
        {
            return added.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

public sealed class MarkContractDisputedHandler(IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<MarkContractDisputed, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(MarkContractDisputed command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, _ => Result.Success, c =>
        {
            var marked = c.MarkDisputed(command.DisputeTicketId, clock.UtcNow);
            return marked.IsError ? Result.Success : marked; // the state moved on (D-041)
        }, cancellationToken);
}

public sealed class ResolveDisputeHandler(
    IDisputeTicketRepository disputes,
    IJobContractRepository contracts,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<ResolveDispute, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(ResolveDispute command, CancellationToken cancellationToken)
    {
        var ticket = await disputes.GetByIdAsync(command.DisputeTicketId, cancellationToken);
        if (ticket is null)
        {
            return DomainErrors.Dispute.NotFound;
        }

        var contract = await contracts.GetByIdAsync(ticket.JobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        var now = clock.UtcNow;
        var resolved = ticket.Resolve(command.Outcome, command.ContractorPercent, command.AdminAccountId, command.Note, now);
        if (resolved.IsError)
        {
            return resolved.Errors;
        }

        var ruled = contract.RecordDisputeRuling(command.Outcome, command.ContractorPercent, now);
        if (ruled.IsError)
        {
            return ruled.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

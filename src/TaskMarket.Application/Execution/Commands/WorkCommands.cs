using ErrorOr;
using FluentValidation;
using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Execution.Commands;

/// <summary>2.13 Contractor StartWork -> WorkStarted. Only the contract's contractor, only when the contract is Funded.</summary>
public sealed record StartWork(Guid ContractorAccountId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

/// <summary>2.14 Contractor CompleteWork -> WorkCompleted (triggers P16). Only the contract's contractor.</summary>
public sealed record CompleteWork(Guid ContractorAccountId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

/// <summary>2.15 Customer ApproveWork -> WorkApproved (triggers P19). Only the contract's customer.</summary>
public sealed record ApproveWork(Guid CustomerAccountId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

/// <summary>
/// 2.17 Customer RequestRevision -> RevisionRequested. Only the contract's customer, at most MaxRevisions times (read from
/// configuration when the request is made). No text: the customer explains in the chat (D-097).
/// </summary>
public sealed record RequestRevision(Guid CustomerAccountId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

/// <summary>
/// 2.16 System AutoApproveWork -> WorkAutoApproved, sent by the P16 timer. Does nothing if the state moved on or the current
/// completion's AutoApproveAtUtc has not come yet (D-041, D-096).
/// </summary>
public sealed record AutoApproveWork(Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class StartWorkValidator : AbstractValidator<StartWork>
{
    public StartWorkValidator()
    {
        RuleFor(x => x.ContractorAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
    }
}

public sealed class CompleteWorkValidator : AbstractValidator<CompleteWork>
{
    public CompleteWorkValidator()
    {
        RuleFor(x => x.ContractorAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
    }
}

public sealed class ApproveWorkValidator : AbstractValidator<ApproveWork>
{
    public ApproveWorkValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
    }
}

public sealed class RequestRevisionValidator : AbstractValidator<RequestRevision>
{
    public RequestRevisionValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
    }
}

/// <summary>Loads the contract, checks who acts on it (spec section 14: ownership in the handler), changes and saves it.</summary>
public abstract class WorkCommandHandler(IJobContractRepository contracts, IUnitOfWork unitOfWork)
{
    protected async ValueTask<ErrorOr<Success>> ChangeAsync(
        Guid jobContractId,
        Func<JobContract, ErrorOr<Success>> isAllowed,
        Func<JobContract, ErrorOr<Success>> change,
        CancellationToken cancellationToken)
    {
        var contract = await contracts.GetByIdAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return DomainErrors.JobContract.NotFound;
        }

        var allowed = isAllowed(contract);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        var result = change(contract);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }

    protected static ErrorOr<Success> IsContractor(JobContract contract, Guid accountId) =>
        contract.ContractorAccountId == accountId ? Result.Success : DomainErrors.JobContract.NotContractor;

    protected static ErrorOr<Success> IsCustomer(JobContract contract, Guid accountId) =>
        contract.CustomerAccountId == accountId ? Result.Success : DomainErrors.JobContract.NotCustomer;
}

public sealed class StartWorkHandler(IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<StartWork, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(StartWork command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, c => IsContractor(c, command.ContractorAccountId),
            c => c.StartWork(clock.UtcNow), cancellationToken);
}

public sealed class CompleteWorkHandler(
    IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock, IOptions<MarketplaceOptions> options)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<CompleteWork, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(CompleteWork command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, c => IsContractor(c, command.ContractorAccountId),
            c => c.CompleteWork(options.Value.AutoApproveAfter, clock.UtcNow), cancellationToken);
}

public sealed class ApproveWorkHandler(IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<ApproveWork, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(ApproveWork command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, c => IsCustomer(c, command.CustomerAccountId),
            c => c.ApproveWork(clock.UtcNow), cancellationToken);
}

public sealed class RequestRevisionHandler(
    IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock, IOptions<MarketplaceOptions> options)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<RequestRevision, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(RequestRevision command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, c => IsCustomer(c, command.CustomerAccountId),
            c => c.RequestRevision(options.Value.MaxRevisions, clock.UtcNow), cancellationToken);
}

public sealed class AutoApproveWorkHandler(IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<AutoApproveWork, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(AutoApproveWork command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, _ => Result.Success, c => c.AutoApproveWork(clock.UtcNow), cancellationToken);
}

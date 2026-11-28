using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Execution.Abstractions;

namespace TaskMarket.Application.Execution.Commands;

/// <summary>
/// 2.4 Customer CancelTask -> TaskCancelledByCustomer (triggers P13, P22). Only the contract's customer, only while Funded
/// (owner rule 9, D-113). A StartWork at the same moment is ordered by the contract's rowversion: one of them wins (item D).
/// </summary>
public sealed record CancelTask(Guid CustomerAccountId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

/// <summary>
/// 2.5 Contractor WithdrawFromTask -> TaskCancelledByContractor (triggers P14, P22). Only the contract's contractor, only while
/// Funded (D-113).
/// </summary>
public sealed record WithdrawFromTask(Guid ContractorAccountId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

/// <summary>
/// 2.6 System MarkContractorNoShow -> ContractorNoShow, sent by the P12 timer at NoShowAtUtc (D-114). Does nothing if the work
/// started, the contract ended or the timer is early (D-041).
/// </summary>
public sealed record MarkContractorNoShow(Guid JobContractId) : ICommand<ErrorOr<Success>>;

/// <summary>
/// System RemindContractorToStartWork -> StartWorkReminderDue (D-114, owner addition), sent by the P12 policy for the
/// ScheduledDate. Only while still Funded, and once.
/// </summary>
public sealed record RemindContractorToStartWork(Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class CancelTaskValidator : AbstractValidator<CancelTask>
{
    public CancelTaskValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
    }
}

public sealed class WithdrawFromTaskValidator : AbstractValidator<WithdrawFromTask>
{
    public WithdrawFromTaskValidator()
    {
        RuleFor(x => x.ContractorAccountId).NotEmpty();
        RuleFor(x => x.JobContractId).NotEmpty();
    }
}

public sealed class CancelTaskHandler(IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<CancelTask, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(CancelTask command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, c => IsCustomer(c, command.CustomerAccountId),
            c => c.CancelByCustomer(clock.UtcNow), cancellationToken);
}

public sealed class WithdrawFromTaskHandler(IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<WithdrawFromTask, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(WithdrawFromTask command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, c => IsContractor(c, command.ContractorAccountId),
            c => c.WithdrawFromTask(clock.UtcNow), cancellationToken);
}

public sealed class MarkContractorNoShowHandler(IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<MarkContractorNoShow, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(MarkContractorNoShow command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, _ => Result.Success, c => c.MarkContractorNoShow(clock.UtcNow), cancellationToken);
}

public sealed class RemindContractorToStartWorkHandler(IJobContractRepository contracts, IUnitOfWork unitOfWork, IClock clock)
    : WorkCommandHandler(contracts, unitOfWork), ICommandHandler<RemindContractorToStartWork, ErrorOr<Success>>
{
    public ValueTask<ErrorOr<Success>> Handle(RemindContractorToStartWork command, CancellationToken cancellationToken) =>
        ChangeAsync(command.JobContractId, _ => Result.Success, c => c.RemindToStartWork(clock.UtcNow), cancellationToken);
}

using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Marketplace.Commands;

/// <summary>
/// 2.11 System CloseTask -> TaskClosed (sent by P22). Carries its cause (D-041): it acts only when
/// <paramref name="JobContractId"/> is the task's contract and that contract ended after funding without approved work
/// (D-116; it reads the contract, as MarkTaskCompleted does). Already closed, or anything else: nothing.
/// </summary>
public sealed record CloseTask(Guid TaskId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

/// <summary>2.12 Customer RepostTask -> TaskReposted: a Closed task goes back to Draft (owner choice, D-116). Only its customer.</summary>
public sealed record RepostTask(Guid CustomerAccountId, Guid TaskId) : ICommand<ErrorOr<Success>>;

public sealed class RepostTaskValidator : AbstractValidator<RepostTask>
{
    public RepostTaskValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        RuleFor(x => x.TaskId).NotEmpty();
    }
}

public sealed class CloseTaskHandler(
    ITaskRepository tasks,
    IJobContractRepository contracts,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<CloseTask, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(CloseTask command, CancellationToken cancellationToken)
    {
        var task = await tasks.GetByIdAsync(command.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        if (contract is null || contract.TaskId != task.Id || !contract.HasEndedWithoutApprovalAt(clock.UtcNow))
        {
            return Result.Success; // not this task's ended contract: nothing to do
        }

        var result = task.Close(contract.Id, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

public sealed class RepostTaskHandler(ITaskRepository tasks, IUnitOfWork unitOfWork, IClock clock)
    : ICommandHandler<RepostTask, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(RepostTask command, CancellationToken cancellationToken)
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

        var result = task.Repost(clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

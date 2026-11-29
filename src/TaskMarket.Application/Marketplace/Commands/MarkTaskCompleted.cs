using ErrorOr;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Marketplace.Commands;

/// <summary>
/// System MarkTaskCompleted -> TaskCompleted (D-107, owner decision; not in spec section 7), sent by MarkTaskCompletedPolicy
/// when the task's contract is approved. Carries its cause (D-041): it acts only when <paramref name="JobContractId"/> is the
/// task's contract and that contract's work is approved or a dispute was resolved for the contractor (D-122); already Completed, or anything else, does nothing.
/// </summary>
public sealed record MarkTaskCompleted(Guid TaskId, Guid JobContractId) : ICommand<ErrorOr<Success>>;

public sealed class MarkTaskCompletedHandler(
    ITaskRepository tasks,
    IJobContractRepository contracts,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<MarkTaskCompleted, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(MarkTaskCompleted command, CancellationToken cancellationToken)
    {
        var task = await tasks.GetByIdAsync(command.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        var contract = await contracts.GetByIdAsync(command.JobContractId, cancellationToken);
        if (contract is null || contract.TaskId != task.Id || !contract.IsReleaseDue)
        {
            return Result.Success; // not this task's approved contract: nothing to do
        }

        var result = task.MarkCompleted(contract.Id, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

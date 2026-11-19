using ErrorOr;
using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Execution.Abstractions;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Application.Execution.Commands;

/// <summary>
/// 1.21 System HireContractor (sent by P7): creates the JobContract (ContractorHired) and marks the Task Assigned with
/// the agreed date (D-060), in one transaction as row 1.21 states (D-040). Idempotent: a second run for the same agreement does nothing.
/// </summary>
public sealed record HireContractor(
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId,
    decimal Price,
    DateTime ScheduledDateUtc,
    HireSource Source,
    Guid SourceId) : ICommand<ErrorOr<Success>>;

public sealed class HireContractorHandler(
    IJobContractRepository contracts,
    ITaskRepository tasks,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options) : ICommandHandler<HireContractor, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(HireContractor command, CancellationToken cancellationToken)
    {
        if (await contracts.GetBySourceIdAsync(command.SourceId, cancellationToken) is not null)
        {
            return Result.Success;
        }

        var task = await tasks.GetByIdAsync(command.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        var hired = JobContract.Hire(command.TaskId, command.CustomerAccountId, command.ContractorProfileId,
            command.ContractorAccountId, command.Price, command.ScheduledDateUtc, command.Source, command.SourceId,
            options.Value.PaymentWindow, clock.UtcNow);
        if (hired.IsError)
        {
            return hired.Errors;
        }

        var assigned = task.MarkAssigned(hired.Value.Id, command.ScheduledDateUtc, clock.UtcNow);
        if (assigned.IsError)
        {
            return assigned.Errors;
        }

        contracts.Add(hired.Value);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

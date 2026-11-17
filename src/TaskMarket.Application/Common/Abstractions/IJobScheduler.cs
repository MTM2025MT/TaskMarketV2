using Mediator;

namespace TaskMarket.Application.Common.Abstractions;

/// <summary>
/// Schedules a System command to run at a deadline (time-based policies, spec section 5).
/// When the job fires, the command re-checks the aggregate state and does nothing if the state has moved on.
/// </summary>
public interface IJobScheduler
{
    /// <returns>The scheduled job id.</returns>
    string Schedule<TCommand>(TCommand command, DateTime runAtUtc)
        where TCommand : IBaseCommand;

    void Cancel(string jobId);
}

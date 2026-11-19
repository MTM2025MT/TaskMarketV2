using ErrorOr;
using Hangfire;
using Mediator;
using Microsoft.Extensions.Logging;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;

namespace TaskMarket.Infrastructure.Jobs;

/// <summary>Recurring Hangfire job that dispatches the outbox.</summary>
public sealed class OutboxProcessorJob(OutboxProcessor processor)
{
    public const string RecurringJobId = "outbox-processor";

    [DisableConcurrentExecution(timeoutInSeconds: 120)]
    [AutomaticRetry(Attempts = 0)] // the processor retries individual messages itself
    public Task RunAsync(CancellationToken cancellationToken) => processor.ProcessAllAsync(cancellationToken);
}

/// <summary>Hangfire job that sends a scheduled System command (time-based policies).</summary>
public sealed class ScheduledCommandJob(ISender sender, ILogger<ScheduledCommandJob> logger)
{
    public async Task RunAsync<TCommand>(TCommand command, CancellationToken cancellationToken)
        where TCommand : IBaseCommand
    {
        var result = await sender.Send((object)command, cancellationToken);
        if (result is IErrorOr { IsError: true, Errors: { } errors })
        {
            logger.LogWarning("Scheduled command {Command} returned errors", typeof(TCommand).Name);
            throw new PolicyCommandFailedException($"Scheduled {typeof(TCommand).Name}", errors);
        }
    }
}

public static class HangfireSchedule
{
    /// <summary>
    /// Hangfire keeps schedule times in whole seconds and drops the fraction, so a job could run up to a second before
    /// its deadline, find that the deadline has not passed, and do nothing, with no later run. Rounding up prevents that (D-085).
    /// </summary>
    public static DateTimeOffset NotBefore(DateTime runAtUtc)
    {
        var runAt = new DateTimeOffset(DateTime.SpecifyKind(runAtUtc, DateTimeKind.Utc));
        var fraction = runAt.Ticks % TimeSpan.TicksPerSecond;
        return fraction == 0 ? runAt : runAt.AddTicks(TimeSpan.TicksPerSecond - fraction);
    }
}

internal sealed class HangfireJobScheduler(IBackgroundJobClient client) : IJobScheduler
{
    public string Schedule<TCommand>(TCommand command, DateTime runAtUtc)
        where TCommand : IBaseCommand =>
        client.Schedule<ScheduledCommandJob>(
            job => job.RunAsync(command, CancellationToken.None),
            HangfireSchedule.NotBefore(runAtUtc));

    public void Cancel(string jobId) => client.Delete(jobId);
}

internal sealed class SystemClock(TimeProvider timeProvider) : IClock
{
    public DateTime UtcNow => timeProvider.GetUtcNow().UtcDateTime;
}

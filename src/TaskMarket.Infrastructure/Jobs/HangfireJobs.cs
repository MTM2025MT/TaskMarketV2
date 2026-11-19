using ErrorOr;
using Hangfire;
using Mediator;
using Microsoft.Extensions.Logging;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Application.Finance.Commands;
using Microsoft.Extensions.DependencyInjection;

namespace TaskMarket.Infrastructure.Jobs;

/// <summary>Recurring Hangfire job that dispatches the outbox.</summary>
public sealed class OutboxProcessorJob(OutboxProcessor processor)
{
    public const string RecurringJobId = "outbox-processor";

    [DisableConcurrentExecution(timeoutInSeconds: 120)]
    [AutomaticRetry(Attempts = 0)] // the processor retries individual messages itself
    public Task RunAsync(CancellationToken cancellationToken) => processor.ProcessAllAsync(cancellationToken);
}

/// <summary>Daily recurring job: contracts and their escrow must agree (D-087). Mismatches are emailed to the Admins.</summary>
public sealed class PaymentReconciliationJob(ISender sender)
{
    public const string RecurringJobId = "payment-reconciliation";

    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task RunAsync(CancellationToken cancellationToken) =>
        await sender.Send(new ReconcileEscrowFunding(), cancellationToken);
}

/// <summary>
/// Hourly recurring job (D-093): asks the gateway about every capture waiting for confirmation (D-086). Each payment is
/// checked in its own scope, so one failure does not stop the others. Returns how many payments were checked.
/// </summary>
public sealed class PaymentConfirmationJob(IServiceScopeFactory scopes, ILogger<PaymentConfirmationJob> logger)
{
    public const string RecurringJobId = "payment-confirmation";

    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    [AutomaticRetry(Attempts = 0)] // the next hourly run is the retry
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> ids;
        using (var scope = scopes.CreateScope())
        {
            ids = await scope.ServiceProvider.GetRequiredService<IEscrowPaymentRepository>()
                .GetIdsAwaitingConfirmationAsync(cancellationToken);
        }

        foreach (var id in ids)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<ISender>()
                    .Send(new ConfirmEscrowCapture(id), cancellationToken);
                if (result.IsError)
                {
                    logger.LogWarning("ConfirmEscrowCapture for {EscrowPaymentId} returned {Code}", id, result.FirstError.Code);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "ConfirmEscrowCapture failed for escrow payment {EscrowPaymentId}", id);
            }
        }

        return ids.Count;
    }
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

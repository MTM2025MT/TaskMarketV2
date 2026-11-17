using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Events;
using TaskMarket.Domain.Common;
using TaskMarket.Infrastructure.Persistence;
using TaskMarket.Infrastructure.Persistence.Outbox;

namespace TaskMarket.Infrastructure.Jobs;

/// <summary>Configuration section "Outbox".</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public int BatchSize { get; init; } = 50;
    public int MaxAttempts { get; init; } = 5;

    /// <summary>Hangfire cron for the recurring dispatch job (6 fields = with seconds).</summary>
    public string Cron { get; init; } = "*/10 * * * * *";
}

/// <summary>
/// Dispatches outbox messages to their policy handlers (IDomainEventHandler&lt;T&gt;), each in its own DI scope.
/// Every handler that succeeds is recorded in OutboxMessageConsumers, so a retry only re-runs the handlers that failed.
/// A message is marked processed when all its handlers succeeded; failures are retried up to MaxAttempts.
/// </summary>
public sealed class OutboxProcessor(
    AppDbContext dbContext,
    IServiceScopeFactory scopeFactory,
    IClock clock,
    IOptions<OutboxOptions> options,
    ILogger<OutboxProcessor> logger)
{
    private static readonly MethodInfo InvokeMethod =
        typeof(OutboxProcessor).GetMethod(nameof(InvokeHandler), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Processes batches until nothing new is pending (events raised by handlers during this run are included).
    /// A message that fails is not retried within the same run; the next run retries it.
    /// Returns the number of messages successfully processed.
    /// </summary>
    public async Task<int> ProcessAllAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var attempted = new HashSet<Guid>();
        var processed = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            var exclude = attempted.ToList();
            var messages = await dbContext.OutboxMessages
                .Where(m => m.ProcessedOnUtc == null && m.Attempts < settings.MaxAttempts && !exclude.Contains(m.Id))
                .OrderBy(m => m.OccurredOnUtc)
                .Take(settings.BatchSize)
                .ToListAsync(cancellationToken);

            if (messages.Count == 0)
            {
                break;
            }

            foreach (var message in messages)
            {
                attempted.Add(message.Id);
                await ProcessMessageAsync(message, cancellationToken);
                if (message.ProcessedOnUtc is not null)
                {
                    processed++;
                }
            }
        }

        return processed;
    }

    private async Task ProcessMessageAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var eventType = Type.GetType(message.Type);
        if (eventType is null || !typeof(IDomainEvent).IsAssignableFrom(eventType))
        {
            Fail(message, $"Unknown event type '{message.Type}'.", permanent: true);
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        var domainEvent = (IDomainEvent)JsonSerializer.Deserialize(message.Content, eventType, OutboxSerializer.Options)!;
        var handlerContract = typeof(IDomainEventHandler<>).MakeGenericType(eventType);

        List<Type> handlerTypes;
        using (var probe = scopeFactory.CreateScope())
        {
            handlerTypes = probe.ServiceProvider.GetServices(handlerContract).Select(h => h!.GetType()).ToList();
        }

        var alreadyDone = await dbContext.OutboxMessageConsumers
            .Where(c => c.OutboxMessageId == message.Id)
            .Select(c => c.HandlerName)
            .ToListAsync(cancellationToken);

        var errors = new List<string>();
        foreach (var handlerType in handlerTypes)
        {
            var handlerName = handlerType.FullName!;
            if (alreadyDone.Contains(handlerName))
            {
                continue;
            }

            try
            {
                using var scope = scopeFactory.CreateScope();
                var handler = scope.ServiceProvider.GetServices(handlerContract).First(h => h!.GetType() == handlerType)!;
                await (Task)InvokeMethod.MakeGenericMethod(eventType).Invoke(null, [handler, domainEvent, cancellationToken])!;

                dbContext.OutboxMessageConsumers.Add(new OutboxMessageConsumer(message.Id, handlerName, clock.UtcNow));
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Outbox handler {Handler} failed for {EventName} {MessageId}",
                    handlerName, message.EventName, message.Id);
                errors.Add($"{handlerName}: {ex.Message}");
            }
        }

        if (errors.Count == 0)
        {
            message.ProcessedOnUtc = clock.UtcNow;
            message.Error = null;
        }
        else
        {
            Fail(message, string.Join(Environment.NewLine, errors), permanent: false);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private void Fail(OutboxMessage message, string error, bool permanent)
    {
        message.Attempts = permanent ? options.Value.MaxAttempts : message.Attempts + 1;
        message.Error = error;
        if (message.Attempts >= options.Value.MaxAttempts)
        {
            logger.LogError("Outbox message {MessageId} ({EventName}) gave up after {Attempts} attempts: {Error}",
                message.Id, message.EventName, message.Attempts, error);
        }
    }

    private static Task InvokeHandler<TEvent>(object handler, IDomainEvent domainEvent, CancellationToken cancellationToken)
        where TEvent : IDomainEvent =>
        ((IDomainEventHandler<TEvent>)handler).Handle((TEvent)domainEvent, cancellationToken);
}

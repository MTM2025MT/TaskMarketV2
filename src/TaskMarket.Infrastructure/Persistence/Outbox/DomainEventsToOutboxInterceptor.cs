using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TaskMarket.Domain.Common;

namespace TaskMarket.Infrastructure.Persistence.Outbox;

/// <summary>
/// On SaveChanges, moves the domain events of every tracked aggregate into OutboxMessages, so they are committed
/// in the same transaction as the state change.
/// </summary>
public sealed class DomainEventsToOutboxInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        WriteOutboxMessages(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        WriteOutboxMessages(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private static void WriteOutboxMessages(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var aggregates = context.ChangeTracker.Entries<IHasDomainEvents>()
            .Select(e => e.Entity)
            .Where(a => a.DomainEvents.Count > 0)
            .ToList();

        if (aggregates.Count == 0)
        {
            return;
        }

        var messages = aggregates.SelectMany(a => a.DomainEvents).Select(OutboxMessage.From).ToList();
        aggregates.ForEach(a => a.ClearDomainEvents());
        context.Set<OutboxMessage>().AddRange(messages);
    }
}

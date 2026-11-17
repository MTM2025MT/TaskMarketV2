using System.Text.Json;
using TaskMarket.Domain.Common;

namespace TaskMarket.Infrastructure.Persistence.Outbox;

/// <summary>A domain event serialized in the same transaction as the aggregate change (spec section 5).</summary>
public sealed class OutboxMessage
{
    public Guid Id { get; private set; }

    /// <summary>Short event name, for humans and queries (for example "AccountRegistered").</summary>
    public string EventName { get; private set; } = null!;

    /// <summary>"Namespace.Type, Assembly" used to deserialize the event.</summary>
    public string Type { get; private set; } = null!;

    public string Content { get; private set; } = null!;
    public DateTime OccurredOnUtc { get; private set; }
    public DateTime? ProcessedOnUtc { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }

    private OutboxMessage() { }

    public static OutboxMessage From(IDomainEvent domainEvent)
    {
        var type = domainEvent.GetType();
        return new OutboxMessage
        {
            Id = domainEvent.EventId,
            EventName = type.Name,
            Type = $"{type.FullName}, {type.Assembly.GetName().Name}",
            Content = JsonSerializer.Serialize(domainEvent, type, OutboxSerializer.Options),
            OccurredOnUtc = domainEvent.OccurredOnUtc,
        };
    }
}

/// <summary>Records that one handler (policy) already processed one message, so a retry never runs it twice.</summary>
public sealed class OutboxMessageConsumer
{
    public Guid OutboxMessageId { get; private set; }
    public string HandlerName { get; private set; } = null!;
    public DateTime ProcessedOnUtc { get; private set; }

    private OutboxMessageConsumer() { }

    public OutboxMessageConsumer(Guid outboxMessageId, string handlerName, DateTime processedOnUtc)
    {
        OutboxMessageId = outboxMessageId;
        HandlerName = handlerName;
        ProcessedOnUtc = processedOnUtc;
    }
}

public static class OutboxSerializer
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General);
}

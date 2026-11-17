namespace TaskMarket.Domain.Common;

/// <summary>Something that happened in the domain. Raised by aggregates, stored in the outbox.</summary>
public interface IDomainEvent
{
    Guid EventId { get; }
    DateTime OccurredOnUtc { get; }
}

/// <summary>Base record for domain events. Concrete events are sealed records.</summary>
public abstract record DomainEvent : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredOnUtc { get; init; }
}

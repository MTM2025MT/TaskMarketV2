namespace TaskMarket.Domain.Common;

/// <summary>Non-generic view used by persistence to collect events from any aggregate.</summary>
public interface IHasDomainEvents
{
    IReadOnlyCollection<IDomainEvent> DomainEvents { get; }
    void ClearDomainEvents();
}

public abstract class AggregateRoot<TId> : Entity<TId>, IHasDomainEvents
    where TId : notnull
{
    private readonly List<IDomainEvent> _domainEvents = [];

    /// <summary>When the aggregate was created (D-058).</summary>
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>When the aggregate last changed: every raised event and every <see cref="Touch"/> moves it forward (D-058).</summary>
    public DateTime UpdatedAtUtc { get; private set; }

    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    /// <summary>Raises an event and moves <see cref="UpdatedAtUtc"/> to the event time.</summary>
    protected void AddDomainEvent(IDomainEvent domainEvent)
    {
        _domainEvents.Add(domainEvent);
        Touch(domainEvent.OccurredOnUtc);
    }

    public void ClearDomainEvents() => _domainEvents.Clear();

    /// <summary>Call once from every factory method, before raising the creation event.</summary>
    protected void MarkCreated(DateTime nowUtc)
    {
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>For state changes that raise no event of their own.</summary>
    protected void Touch(DateTime nowUtc)
    {
        if (nowUtc > UpdatedAtUtc)
        {
            UpdatedAtUtc = nowUtc;
        }
    }
}

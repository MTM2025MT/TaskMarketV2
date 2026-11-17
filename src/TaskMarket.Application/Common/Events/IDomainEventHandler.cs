using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Application.Common.Events;

/// <summary>
/// Handles a domain event dispatched from the outbox. Policies implement this.
/// A policy never changes state itself; it only sends the System command named in spec section 8.
/// Handlers must be idempotent (safe to run twice).
/// </summary>
public interface IDomainEventHandler<in TEvent>
    where TEvent : IDomainEvent
{
    Task Handle(TEvent domainEvent, CancellationToken cancellationToken);
}

/// <summary>Thrown when the command sent by a policy fails, so the outbox records the error and retries.</summary>
public sealed class PolicyCommandFailedException(string policy, IReadOnlyList<Error> errors)
    : Exception($"{policy} failed: {string.Join("; ", errors.Select(e => $"{e.Code}: {e.Description}"))}")
{
    public IReadOnlyList<Error> Errors { get; } = errors;

    public static void ThrowIfError<T>(ErrorOr<T> result, string policy)
    {
        if (result.IsError)
        {
            throw new PolicyCommandFailedException(policy, result.Errors);
        }
    }
}

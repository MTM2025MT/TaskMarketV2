namespace TaskMarket.Application.Common.Abstractions;

public interface IUnitOfWork
{
    /// <summary>Saves all changes. Domain events of tracked aggregates are written to the outbox in the same transaction.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Starts a database transaction. Disposing without commit rolls back.</summary>
    Task<IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Starts a transaction that holds an exclusive lock on <paramref name="lockName"/> until it ends, so two operations
    /// that check each other's state run one after the other (D-074). Load the aggregates after this call.
    /// </summary>
    Task<IUnitOfWorkTransaction> BeginExclusiveTransactionAsync(string lockName, CancellationToken cancellationToken);
}

public interface IUnitOfWorkTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

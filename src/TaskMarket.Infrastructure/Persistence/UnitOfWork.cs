using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TaskMarket.Application.Common.Abstractions;

namespace TaskMarket.Infrastructure.Persistence;

internal sealed class UnitOfWork(AppDbContext dbContext) : IUnitOfWork
{
    private const int LockTimeoutMilliseconds = 10_000;

    public Task SaveChangesAsync(CancellationToken cancellationToken) => dbContext.SaveChangesAsync(cancellationToken);

    public async Task<IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        // Nested calls join the existing transaction; only the outermost one commits.
        if (dbContext.Database.CurrentTransaction is not null)
        {
            return NoOpTransaction.Instance;
        }

        var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        return new EfTransaction(transaction);
    }

    public async Task<IUnitOfWorkTransaction> BeginExclusiveTransactionAsync(string lockName, CancellationToken cancellationToken)
    {
        var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var result = new SqlParameter("@result", SqlDbType.Int) { Direction = ParameterDirection.Output };
            await dbContext.Database.ExecuteSqlRawAsync(
                "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @timeout",
                [
                    result,
                    new SqlParameter("@resource", SqlDbType.NVarChar, 255) { Value = lockName },
                    new SqlParameter("@timeout", SqlDbType.Int) { Value = LockTimeoutMilliseconds },
                ],
                cancellationToken);

            // 0 = granted at once, 1 = granted after waiting; negative = timeout, deadlock or error.
            if ((int)result.Value < 0)
            {
                throw new TimeoutException($"Could not get the lock '{lockName}' (result {result.Value}).");
            }

            return new EfTransaction(transaction);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private sealed class EfTransaction(IDbContextTransaction transaction) : IUnitOfWorkTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }

    private sealed class NoOpTransaction : IUnitOfWorkTransaction
    {
        public static readonly NoOpTransaction Instance = new();

        public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace TaskMarket.Infrastructure.Persistence;

/// <summary>
/// D-043: a lost optimistic-concurrency race (rowversion) or a unique-index violation (for example two accepted bids,
/// two open bids by one contractor) means another request changed the same aggregate first: an invalid state, 409.
/// </summary>
public static class DatabaseConflict
{
    private const int UniqueIndexViolation = 2601;
    private const int UniqueConstraintViolation = 2627;

    public static bool IsConflict(Exception exception) => exception switch
    {
        DbUpdateConcurrencyException => true,
        DbUpdateException { InnerException: SqlException sql } =>
            sql.Number is UniqueIndexViolation or UniqueConstraintViolation,
        _ => false,
    };
}

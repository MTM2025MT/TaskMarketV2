using Microsoft.Extensions.DependencyInjection;
using TaskMarket.Application.Finance.Abstractions;
using TaskMarket.Domain.Finance;

namespace TaskMarket.Infrastructure.Persistence.Repositories;

/// <summary>
/// D-110. <see cref="WriteNowAsync"/> uses its own DbContext (a new scope, its own connection), so the row is saved at once,
/// is never part of a transaction that may roll back, and never waits for a lock held by the caller. The table has no
/// foreign keys for the same reason. <see cref="Add"/> joins the caller's unit of work.
/// </summary>
internal sealed class PaymentAuditLog(AppDbContext dbContext, IServiceScopeFactory scopeFactory) : IPaymentAuditLog
{
    public async Task WriteNowAsync(PaymentAuditEntry entry, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var own = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        own.PaymentAuditEntries.Add(entry);
        await own.SaveChangesAsync(cancellationToken);
    }

    public void Add(PaymentAuditEntry entry) => dbContext.PaymentAuditEntries.Add(entry);
}

using Microsoft.Extensions.DependencyInjection;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Abstractions;

namespace TaskMarket.Api.IntegrationTests.Finance;

/// <summary>The lock that keeps CaptureEscrowFunds and CancelHire of one contract apart (D-074), on a real SQL Server.</summary>
[Collection(ApiCollection.Name)]
public sealed class ExclusiveTransactionTests(TaskMarketApiFactory factory)
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_second_holder_waits_until_the_first_transaction_commits()
    {
        var name = NewLockName();
        using var firstScope = factory.Services.CreateScope();
        using var secondScope = factory.Services.CreateScope();

        var held = await UnitOfWork(firstScope).BeginExclusiveTransactionAsync(name, CancellationToken.None);
        var waiting = UnitOfWork(secondScope).BeginExclusiveTransactionAsync(name, CancellationToken.None);

        await Task.Delay(TimeSpan.FromMilliseconds(300));
        waiting.IsCompleted.ShouldBeFalse();

        await held.CommitAsync(CancellationToken.None);
        await held.DisposeAsync();

        await using var acquired = await waiting.WaitAsync(WaitLimit);
        await acquired.CommitAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_lock_is_released_when_the_transaction_ends_without_a_commit()
    {
        var name = NewLockName();
        using var firstScope = factory.Services.CreateScope();
        using var secondScope = factory.Services.CreateScope();

        var held = await UnitOfWork(firstScope).BeginExclusiveTransactionAsync(name, CancellationToken.None);
        await held.DisposeAsync();

        await using var acquired = await UnitOfWork(secondScope)
            .BeginExclusiveTransactionAsync(name, CancellationToken.None)
            .WaitAsync(WaitLimit);
    }

    [Fact]
    public async Task Different_lock_names_do_not_block_each_other()
    {
        using var firstScope = factory.Services.CreateScope();
        using var secondScope = factory.Services.CreateScope();

        await using var first = await UnitOfWork(firstScope).BeginExclusiveTransactionAsync(NewLockName(), CancellationToken.None);
        await using var second = await UnitOfWork(secondScope)
            .BeginExclusiveTransactionAsync(NewLockName(), CancellationToken.None)
            .WaitAsync(WaitLimit);
    }

    private static IUnitOfWork UnitOfWork(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

    private static string NewLockName() => $"test-lock:{Guid.NewGuid()}";
}

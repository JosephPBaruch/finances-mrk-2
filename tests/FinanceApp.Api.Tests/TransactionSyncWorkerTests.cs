using FinanceApp.Api.Models;
using FinanceApp.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FinanceApp.Api.Tests;

public sealed class TransactionSyncWorkerTests
{
    [Fact]
    public async Task PicksUpDelayedHistoryThenContinuesHourlyWithoutExpiringOlderData()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (_, connection, _) = await database.SeedConnectionAsync("initial");
        var (_, inactive, _) = await database.SeedConnectionAsync("inactive");
        inactive.Status = BankConnectionStatus.RequiresUpdate;
        var now = DateTimeOffset.UtcNow;
        connection.CreatedAt = now.AddMinutes(-6);
        connection.LastSuccessfulSyncAt = connection.CreatedAt;
        inactive.CreatedAt = now.AddDays(-1);
        await database.Context.SaveChangesAsync();

        var plaid = new FakePlaidService();
        var old = TestFactories.Transaction("old") with { Date = DateOnly.FromDateTime(now.AddMonths(-6).UtcDateTime) };
        var recent = TestFactories.Transaction("new") with { Date = DateOnly.FromDateTime(now.UtcDateTime) };
        plaid.SyncResults.Enqueue(new PlaidSyncPage([old], [], [], "history", false));
        plaid.SyncResults.Enqueue(new PlaidSyncPage([recent], [], [], "current", false));
        await using var services = new ServiceCollection()
            .AddSingleton(database.Context)
            .AddSingleton<ITransactionSyncService>(TestFactories.Synchronizer(database.Context, plaid))
            .BuildServiceProvider();
        var worker = new TransactionSyncWorker(services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TransactionSyncWorker>.Instance);

        await worker.SyncDueAsync(now.AddMinutes(-2), CancellationToken.None);
        Assert.Empty(plaid.RequestedCursors);
        await worker.SyncDueAsync(now, CancellationToken.None);
        await worker.SyncDueAsync(now.AddMinutes(30), CancellationToken.None);
        Assert.Equal(["initial"], plaid.RequestedCursors);
        await worker.SyncDueAsync(now.AddMinutes(61), CancellationToken.None);

        Assert.Equal(["initial", "history"], plaid.RequestedCursors);
        Assert.Equal(2, await database.Context.Transactions.CountAsync(t => !t.IsRemoved));
        Assert.Equal("current", connection.TransactionsCursor);
    }
}

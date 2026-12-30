using FinanceApp.Api.Data;
using FinanceApp.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace FinanceApp.Api.Services;

public sealed class TransactionSyncWorker(
    IServiceScopeFactory scopes,
    ILogger<TransactionSyncWorker> logger) : BackgroundService
{
    private static readonly TimeSpan HistoryDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SyncInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(HistoryDelay);
        do
        {
            try
            {
                await SyncDueAsync(DateTimeOffset.UtcNow, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Unable to check connections due for synchronization");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task SyncDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinanceDbContext>();
        var connections = await db.BankConnections.AsNoTracking()
            .Where(x => x.Status == BankConnectionStatus.Active)
            .Select(x => new { x.UserId, x.Id, x.CreatedAt, x.LastSuccessfulSyncAt })
            .ToArrayAsync(cancellationToken);

        // SQLite cannot compare DateTimeOffset. Give Plaid time to prepare history,
        // then resume hourly from the last successful sync, including after downtime.
        foreach (var connection in connections)
        {
            var historyDue = connection.CreatedAt + HistoryDelay;
            if (now < historyDue) continue;
            if (connection.LastSuccessfulSyncAt is { } last && last >= historyDue && now - last < SyncInterval)
                continue;

            try
            {
                await using var syncScope = scopes.CreateAsyncScope();
                var sync = syncScope.ServiceProvider.GetRequiredService<ITransactionSyncService>();
                await sync.SyncAsync(connection.UserId, connection.Id, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Automatic sync failed for connection {ConnectionId}", connection.Id);
            }
        }
    }
}

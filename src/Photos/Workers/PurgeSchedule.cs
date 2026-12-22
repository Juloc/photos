using Base.Data;
using Base.Web;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Photos.Library;

/// <summary>Queues the purge once a day, at 03:00 UTC. A fault is logged and tried again in an hour.</summary>
public sealed class PurgeSchedule(NpgsqlDataSource db, Jobs jobs, TimeProvider clock, ILogger<PurgeSchedule> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                try
                {
                    var now = clock.GetUtcNow();
                    if (now.Hour != 3) continue;                       // one tick an hour: the one of 03:00 UTC queues the day's purge (a done job of the same key would be queued again by every call)
                    var day = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                    await db.InTransactionAsync(async (conn, tx) => { await jobs.QueueAsync(SqlTx.Over(conn, tx), "purge", "nightly-" + day, null, null, stoppingToken); }, stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested) { log.LogWarning(e, "The nightly purge could not be queued; it is tried again in an hour."); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* the server stops */ }
    }
}

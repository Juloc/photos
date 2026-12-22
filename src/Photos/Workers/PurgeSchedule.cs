using Base.Data;
using Base.Web;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Photos.Library;

/// <summary>
/// Queues the purge once a day, at 03:00 UTC, and, at the start and once an hour, the move from the inbox when pictures or deletions wait (the job touches the drive, this only asks the database). A fault is logged and tried again in an hour.
/// </summary>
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
                    var hour = now.ToString("yyyy-MM-dd-HH", System.Globalization.CultureInfo.InvariantCulture);
                    var waits = (await db.QueryAsync("select 1 where exists (select 1 from assets where inbox_since is not null) or exists (select 1 from tree_deletes)", static r => true, stoppingToken)).Count > 0;
                    if (waits) await db.InTransactionAsync(async (conn, tx) => { await jobs.QueueAsync(SqlTx.Over(conn, tx), InboxMover.JobKind, "hourly-" + hour, null, null, stoppingToken); }, stoppingToken);
                    if (now.Hour != 3) continue;                       // one tick an hour: the one of 03:00 UTC queues the day's purge (a done job of the same key would be queued again by every call)
                    var day = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                    await db.InTransactionAsync(async (conn, tx) => { await jobs.QueueAsync(SqlTx.Over(conn, tx), "purge", "nightly-" + day, null, null, stoppingToken); }, stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested) { log.LogWarning(e, "The hourly work could not be queued; it is tried again in an hour."); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* the server stops */ }
    }
}

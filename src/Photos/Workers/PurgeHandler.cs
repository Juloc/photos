using Base.Web;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Photos.Library;

/// <summary>The job "purge": the bin after 30 days and the files no library holds (<see cref="PhotoWrites.PurgeAsync"/>). Safe to run twice.</summary>
public sealed class PurgeHandler(NpgsqlDataSource db, Inbox inbox, DerivedCache cache, Jobs jobs, TimeProvider clock, ILogger<PurgeHandler> log) : IJobHandler
{
    public string Kind => "purge";

    public async Task RunAsync(JobContext job, CancellationToken ct)
    {
        var removed = await PhotoWrites.PurgeAsync(db, inbox, cache, jobs, clock.GetUtcNow(), ct);
        log.LogInformation("The purge removed {Count} file(s) that no library holds.", removed);
    }
}

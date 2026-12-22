using Base.Data;
using Base.Web;
using Npgsql;

namespace Photos.Sources;

/// <summary>The job "folders": looks which folders lie below the sources root and keeps the list for the page that adds a source. Queued only by a person who asks. A fault of the drive is a state of the list, never a retry.</summary>
public sealed class SourceFoldersHandler(NpgsqlDataSource db, SourceFolders folders, JobRuns runs, TimeProvider clock) : IJobHandler
{
    public const string JobKind = "folders", Step = "look";

    public string Kind => JobKind;

    public async Task RunAsync(JobContext job, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select run_id from source_root where id = 1 and state = 'looking'", static r => r.IsDBNull(0) ? (long?)null : r.GetInt64(0), ct);
        if (rows.Count == 0) return;
        var run = rows[0];
        if (run is { } started) await runs.StepAsync(started, Step, "running", ct);
        var (state, found) = await folders.LookAsync(ct);
        await db.ExecAsync("update source_root set state = $1, folders = $2, looked_at = $3 where id = 1", ct, state, found, clock.GetUtcNow());
        if (run is { } done) await runs.EndAsync(done, state == "ok" ? "ok" : "source_" + state, ct);
    }
}

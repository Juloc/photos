using Base.Core;
using Base.Data;
using Base.Web;

namespace Photos.Sources;

/// <summary>The writes of the sources that take more than one statement (the transaction is the caller's, SVC-01). Who may do them is the service's question.</summary>
public static class SourceWrites
{
    public const string JobKind = "source";

    /// <summary>SQL: a part of a read of the source <c>s</c> waits or runs.</summary>
    public const string Reading = "exists (select 1 from jobs j where j.kind = 'source' and j.state in ('waiting', 'running') and starts_with(j.key, s.id::text || ':'))";

    /// <summary>
    /// Starts a read of a source: a new generation, so a left part of an older one does nothing. False when one runs already. <paramref name="approveMissing"/> is a person's yes to what the last read wanted to mark as missing.
    /// </summary>
    public static async ValueTask<bool> StartReadAsync(SqlTx tx, Guid source, long run, bool approveMissing, Jobs jobs, CancellationToken ct)
    {
        var rows = await tx.QueryAsync($"""
            update sources s set state = 'reading', phase = 'walk', generation = generation + 1, run_id = $2,
                   approved_missing = case when $3::boolean then pending_missing else 0 end, pending_missing = 0, added = 0, failed = 0
            where s.id = $1 and not (s.state = 'reading' and {Reading})
            returning generation
            """, static r => r.GetInt32(0), ct, source, run, approveMissing);
        if (rows.Count == 0) return false;
        await jobs.QueueAsync(tx, JobKind, $"{source}:{rows[0]}:0", new SourceJob(source, rows[0], 0), null, ct);
        return true;
    }

    /// <summary>
    /// A person asks for a read: of a source of their own, or of any for an administrator (<paramref name="all"/>); another one is "not found". The run of the progress page is made here, so the page shows it at once. False when a read
    /// runs already. <paramref name="approveMissing"/> answers the question of the last read and is taken only while one is open.
    /// </summary>
    public static async ValueTask<Result<bool>> AskReadAsync(SqlTx tx, Guid source, Guid person, bool all, bool approveMissing, JobRuns runs, Jobs jobs, CancellationToken ct)
    {
        var rows = await tx.QueryAsync($"select s.folder, s.state, s.run_id, {Reading} from sources s where s.id = $1 and (s.person = $2 or $3::boolean) for no key update of s",
            static r => (Folder: r.GetString(0), State: r.GetString(1), Run: r.IsDBNull(2) ? (long?)null : r.GetInt64(2), Busy: r.GetBoolean(3)), ct, source, person, all);
        if (rows.Count == 0) return Error.NotFound();
        var row = rows[0];
        if (approveMissing && row.State != "confirm") return false;
        if (row.State == "reading")
        {
            if (row.Busy) return false;
            if (row.Run is { } left) await runs.EndAsync(left, "source_failed", ct);      // its job is gone: the run would stay open for ever
        }
        var run = await runs.StartAsync("photos.source", row.Folder, [new(SourceReader.LookStep, 1), new(SourceReader.ReadStep, 9)], source.ToString(), person.ToString(), ct);
        return await StartReadAsync(tx, source, run, approveMissing, jobs, ct);
    }

    /// <summary>Asks for a look at the folders below the sources root (a job does it); nothing when one is under way.</summary>
    public static async ValueTask LookAsync(SqlTx tx, Guid person, JobRuns runs, Jobs jobs, CancellationToken ct)
    {
        var busy = await tx.QueryAsync("select 1 from source_root r where r.id = 1 and r.state = 'looking' and exists (select 1 from jobs j where j.kind = 'folders' and j.state in ('waiting', 'running'))", static r => true, ct);
        if (busy.Count > 0) return;
        var run = await runs.StartAsync("photos.folders", "Fotos", [new(SourceFoldersHandler.Step)], null, person.ToString(), ct);
        await tx.ExecAsync("insert into source_root (id, state, run_id) values (1, 'looking', $1) on conflict (id) do update set state = 'looking', run_id = $1", ct, run);
        await jobs.QueueAsync(tx, SourceFoldersHandler.JobKind, "look", null, null, ct);
    }

    /// <summary>
    /// Takes a source away: its pictures leave the library of its person, nothing on the drive is touched. A picture that the person also uploaded, or that another of their sources holds, stays; a picture they had hidden goes with the source.
    /// The assets nobody holds any more go with the purge, with their small pictures (and, for one that somebody uploaded once, its file in the originals tree).
    /// </summary>
    public static async ValueTask<bool> RemoveAsync(SqlTx tx, Guid source, Jobs jobs, CancellationToken ct)
    {
        var person = await tx.QueryAsync("select person from sources where id = $1 for update", static r => r.GetGuid(0), ct, source);
        if (person.Count == 0) return false;
        await tx.ExecAsync("""
            delete from library_items li
            where li.person = $2 and (li.source = 'folder' or li.hidden_at is not null)
              and exists (select 1 from asset_files f where f.source = $1 and f.asset = li.asset)
              and not exists (select 1 from asset_files f join sources s on s.id = f.source where f.asset = li.asset and s.person = li.person and s.id <> $1)
            """, ct, source, person[0]);
        await tx.ExecAsync("delete from sources where id = $1", ct, source);
        await jobs.QueueAsync(tx, "purge", "source-" + source.ToString("N"), null, null, ct);
        return true;
    }
}

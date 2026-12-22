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

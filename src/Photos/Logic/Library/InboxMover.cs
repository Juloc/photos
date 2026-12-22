using Base.Data;
using Base.Web;
using Microsoft.Extensions.Logging;
using Npgsql;
using Photos.Sources;

namespace Photos.Library;

/// <summary>
/// Moves what waits in the inbox into the originals tree and deletes there what the purge removed (decision 11), a part at a time. Every picture: copy, flush, compare size and hash, then switch its row, then remove the inbox copy, so there is a
/// complete copy at every moment, also when the power goes. When the drive does not answer or the tree is not there, the next try waits longer each time, up to an hour, and the pictures stay usable from the inbox.
/// </summary>
public sealed class InboxMover(NpgsqlDataSource db, OriginalsTree tree, Inbox inbox, Jobs jobs, TimeProvider clock, ILogger<InboxMover> log)
{
    public const string JobKind = "inbox";

    private static readonly TimeSpan Lot = TimeSpan.FromSeconds(20), LongestPause = TimeSpan.FromHours(1);
    private const int Most = 500;

    /// <summary>For tests only: told when a step is done (<c>written</c>, <c>switched</c>), so a test can cut the power there.</summary>
    public Action<string>? AtStep { get; set; }

    private sealed record Waiting(Guid Asset, long Bytes, byte[] Sha, string Type, DateTime? Taken);
    private sealed record State(string? Marker, int Failures, DateTimeOffset? NextTry);

    /// <summary>One part of the work; true when more is left to do now.</summary>
    public async Task<bool> PassAsync(CancellationToken ct)
    {
        var state = (await db.QueryAsync("select marker, failures, next_try from originals_tree where id = 1",
            static r => new State(r.IsDBNull(0) ? null : r.GetString(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateTimeOffset>(2)), ct)).FirstOrDefault() ?? new State(null, 0, null);
        if (state.NextTry is { } next && next > clock.GetUtcNow()) return false;       // a try is queued for then; nothing is looked at before
        await CleanInboxAsync(ct);
        var waiting = await db.QueryAsync("""
            select a.id, a.bytes, a.sha256, a.media_type, coalesce(a.taken_local, (select li.import_taken from library_items li where li.asset = a.id and li.import_taken is not null order by li.added_at limit 1))
            from assets a where a.inbox_since is not null order by a.inbox_tries, a.inbox_since, a.id limit $1
            """,
            static r => new Waiting(r.GetGuid(0), r.GetInt64(1), r.GetFieldValue<byte[]>(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetDateTime(4)), ct, Most);
        var deletes = await db.QueryAsync("select path, bytes from tree_deletes order by added, path limit $1", static r => (Path: r.GetString(0), Bytes: r.GetInt64(1)), ct, Most);
        if (waiting.Count == 0 && deletes.Count == 0)
        {
            await db.ExecAsync("update originals_tree set state = 'ok', failures = 0, next_try = null, since = null where id = 1 and state <> 'ok'", ct);
            return false;
        }

        try
        {
            var root = await LocateAsync(state, ct);
            if (root is null) { await FailedAsync("not_there", state, ct); return false; }
            await tree.CleanAsync(root, ct);
            foreach (var (path, bytes) in deletes)
            {
                // a picture that has this path again keeps its file
                if ((await db.QueryAsync("select 1 from assets where path = $1", static r => true, ct, path)).Count == 0) await tree.DeleteAsync(root, path, bytes, ct);
                await db.ExecAsync("delete from tree_deletes where path = $1", ct, path);
            }
            var started = clock.GetTimestamp();
            foreach (var picture in waiting)
            {
                if (clock.GetElapsedTime(started) > Lot) return true;
                await MoveAsync(root, picture, ct);
            }
            await db.ExecAsync("update originals_tree set state = 'ok', failures = 0, next_try = null, since = null where id = 1", ct);
            return waiting.Count == Most || deletes.Count == Most;
        }
        catch (SourceUnreachableException) { await FailedAsync("unreachable", state, ct); return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("The originals tree could not be written: {Error}", e.Message);
            await FailedAsync("unwritable", state, ct);
            return false;
        }
    }

    /// <summary>The folder of the tree; on the first time it gets its marker, which is kept in the database.</summary>
    private async Task<string?> LocateAsync(State state, CancellationToken ct)
    {
        IReadOnlyList<(string, long)> known = state.Marker is not null ? []
            : await db.QueryAsync("select path, bytes from assets where path is not null order by created limit 20", static r => (r.GetString(0), r.GetInt64(1)), ct);
        var root = await tree.LocateAsync(state.Marker, known, ct);
        if (root is null || state.Marker is not null) return root;
        var marker = await tree.MarkAsync(root, ct);
        await db.ExecAsync("insert into originals_tree (id, marker) values (1, $1) on conflict (id) do update set marker = excluded.marker where originals_tree.marker is null", ct, marker);
        return root;
    }

    private async Task MoveAsync(string root, Waiting picture, CancellationToken ct)
    {
        var copy = inbox.PathOf(picture.Asset, picture.Type);
        if (!File.Exists(copy))
        {
            log.LogError("The inbox copy of asset {Asset} is missing.", picture.Asset);
            await LaterAsync(picture.Asset, ct);
            return;
        }
        string relative;
        try
        {
            relative = await tree.PutAsync(root, () => new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true),
                OriginalPaths.Relative(picture.Taken, picture.Sha, picture.Type), picture.Bytes, picture.Sha, ct);
        }
        catch (InboxDamagedException)
        {
            log.LogError("The inbox copy of asset {Asset} is damaged; it stays.", picture.Asset);
            await LaterAsync(picture.Asset, ct);
            return;
        }
        AtStep?.Invoke("written");
        await using (var tx = await SqlTx.BeginAsync(db, ct))
        {
            if (await tx.ExecAsync("update assets set path = $2, inbox_since = null, inbox_tries = 0 where id = $1 and inbox_since is not null", ct, picture.Asset, relative) == 1)
                await tx.ExecAsync("delete from tree_deletes where path = $1", ct, relative);
            else
                await tx.ExecAsync("insert into tree_deletes (path, bytes) values ($1, $2) on conflict (path) do nothing", ct, relative, picture.Bytes);       // the picture went meanwhile
            await tx.CommitAsync(ct);
        }
        AtStep?.Invoke("switched");
        inbox.Delete(picture.Asset, picture.Type);
    }

    private Task LaterAsync(Guid asset, CancellationToken ct) => db.ExecAsync("update assets set inbox_tries = inbox_tries + 1 where id = $1", ct, asset);

    private async Task FailedAsync(string problem, State state, CancellationToken ct)
    {
        var failures = state.Failures + 1;
        var pause = TimeSpan.FromMinutes(1 << Math.Min(failures - 1, 6));
        if (pause > LongestPause) pause = LongestPause;
        var now = clock.GetUtcNow();
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await tx.ExecAsync("""
            insert into originals_tree (id, state, failures, next_try, since) values (1, $1, $2, $3, $4)
            on conflict (id) do update set state = $1, failures = $2, next_try = $3, since = coalesce(originals_tree.since, $4)
            """, ct, problem, failures, now + pause, now);
        await jobs.QueueAsync(tx, JobKind, "retry-" + Guid.CreateVersion7(), null, now + pause, ct);
        await tx.CommitAsync(ct);
        log.LogInformation("The originals tree is {Problem}; the next try is in {Minutes} minute(s).", problem, pause.TotalMinutes);
    }

    /// <summary>Removes inbox copies that are not needed: of a picture that is in the tree now (a move cut off before its last step), and, after a day, of no picture at all (an upload that did not come to an end).</summary>
    private async Task CleanInboxAsync(CancellationToken ct)
    {
        var copies = inbox.Copies().Take(5000).ToList();
        if (copies.Count > 0)
        {
            var rows = (await db.QueryAsync("select id, path is not null and inbox_since is null from assets where id = any($1)", static r => (Id: r.GetGuid(0), Moved: r.GetBoolean(1)), ct, copies.Select(c => c.Asset).ToArray()))
                .ToDictionary(r => r.Id, r => r.Moved);
            var old = clock.GetUtcNow().UtcDateTime.AddDays(-1);
            foreach (var (asset, path) in copies)
                if (rows.TryGetValue(asset, out var moved) ? moved : File.GetLastWriteTimeUtc(path) < old) File.Delete(path);
        }
        inbox.CleanTmp(clock.GetUtcNow());
    }
}

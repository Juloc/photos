using System.Net;
using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Base.Data;
using Base.Ui;
using Base.Web;
using Base.Web.Notifications;
using Microsoft.Extensions.Logging;
using Npgsql;
using Photos.Sources;

namespace Photos.Library;

/// <summary>
/// Moves what waits in the inbox into the originals tree, reads what was moved once more before the inbox copy goes, and deletes in the tree what the purge removed (decision 11), a part at a time. Every picture: copy, flush, compare size and hash,
/// switch its row; the inbox copy stays at least three days and until the tree gave the picture back again. A second read that fails puts the picture back into the inbox and it is moved anew. When the drive does not answer or the tree is not there,
/// the next try waits longer each time, up to an hour, and the pictures stay usable from the inbox.
/// </summary>
public sealed class InboxMover(NpgsqlDataSource db, OriginalsTree tree, Inbox inbox, InboxKeeper keeper, Jobs jobs, Notifier notifier, TextCatalog texts, TimeProvider clock, ILogger<InboxMover> log)
{
    public const string JobKind = "inbox";

    private static readonly TimeSpan Lot = TimeSpan.FromSeconds(20), LongestPause = TimeSpan.FromHours(1);
    private const int Most = 500;

    /// <summary>For tests only: told when a step is done (<c>written</c>, <c>switched</c>), so a test can cut the power there.</summary>
    public Action<string>? AtStep { get; set; }

    private sealed record Waiting(Guid Asset, long Bytes, byte[] Sha, string Type, DateTime? Taken);
    private sealed record Kept(Guid Asset, string Path, long Bytes, byte[] Sha, string Type, DateTimeOffset Since);
    private sealed record State(string? Marker, int Failures, DateTimeOffset? NextTry);

    /// <summary>One part of the work; true when more is left to do now.</summary>
    public async Task<bool> PassAsync(CancellationToken ct)
    {
        await keeper.CleanAsync(ct);
        await keeper.LookAtCopiesAsync(ct);
        var more = await TreeAsync(ct);
        await TellAsync(ct);
        return more;
    }

    /// <summary>What needs the drive; it is not asked when there is nothing to do or a later try is queued.</summary>
    private async Task<bool> TreeAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var waiting = await db.QueryAsync("""
            select a.id, a.bytes, a.sha256, a.media_type, coalesce(a.taken_local, (select li.import_taken from library_items li where li.asset = a.id and li.import_taken is not null order by li.added_at limit 1))
            from assets a where a.inbox_since is not null order by a.inbox_tries, a.inbox_since, a.id limit $1
            """,
            static r => new Waiting(r.GetGuid(0), r.GetInt64(1), r.GetFieldValue<byte[]>(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetDateTime(4)), ct, Most);
        var deletes = await db.QueryAsync("select path, bytes from tree_deletes order by added, path limit $1", static r => (Path: r.GetString(0), Bytes: r.GetInt64(1)), ct, Most);
        var due = await db.QueryAsync("""
            select id, path, bytes, sha256, media_type, kept_since from assets
            where kept_since is not null and path is not null and copy_problem_since is null and (kept_since <= $1 or (checked_at is null and kept_since <= $2))
            order by kept_since, id limit $3
            """, static r => new Kept(r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.GetFieldValue<byte[]>(3), r.GetString(4), r.GetFieldValue<DateTimeOffset>(5)), ct, now - InboxKeeper.KeepCopy, now - InboxKeeper.FirstCheck, Most);
        var state = (await db.QueryAsync("select marker, failures, next_try from originals_tree where id = 1",
            static r => new State(r.IsDBNull(0) ? null : r.GetString(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateTimeOffset>(2)), ct)).FirstOrDefault() ?? new State(null, 0, null);
        if (waiting.Count == 0 && deletes.Count == 0 && due.Count == 0)
        {
            await db.ExecAsync("update originals_tree set state = 'ok', failures = 0, next_try = null, since = null where id = 1 and state <> 'ok'", ct);
            return false;
        }
        if (state.NextTry is { } next && next > now) return false;       // a try is queued for then; the drive is not asked before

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
            var again = false;
            foreach (var copy in due)
            {
                if (clock.GetElapsedTime(started) > Lot) return true;
                again |= await CheckAsync(root, copy, ct);
            }
            await db.ExecAsync("update originals_tree set state = 'ok', failures = 0, next_try = null, since = null where id = 1", ct);
            return again || waiting.Count == Most || deletes.Count == Most || due.Count == Most;
        }
        catch (SourceUnreachableException) { await FailedAsync("unreachable", state, ct); return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("The originals tree could not be used: {Error}", e.Message);
            await FailedAsync("unwritable", state, ct);
            return false;
        }
    }

    /// <summary>The folder of the tree; on the first time it gets its marker. Both are kept in the database.</summary>
    private async Task<string?> LocateAsync(State state, CancellationToken ct)
    {
        IReadOnlyList<(string, long)> known = state.Marker is not null ? []
            : await db.QueryAsync("select path, bytes from assets where path is not null order by created limit 20", static r => (r.GetString(0), r.GetInt64(1)), ct);
        var root = await tree.LocateAsync(state.Marker, known, ct);
        if (root is null) return null;
        var marker = state.Marker ?? await tree.MarkAsync(root, ct);
        await db.ExecAsync("""
            insert into originals_tree (id, marker, root) values (1, $1, $2)
            on conflict (id) do update set marker = coalesce(originals_tree.marker, excluded.marker), root = excluded.root
            """, ct, marker, root);
        return root;
    }

    private async Task MoveAsync(string root, Waiting picture, CancellationToken ct)
    {
        var copy = inbox.PathOf(picture.Asset, picture.Type);
        var wanted = OriginalPaths.Relative(picture.Taken, picture.Sha, picture.Type);
        string relative;
        if (File.Exists(copy))
        {
            try
            {
                relative = await tree.PutAsync(root, () => new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true), wanted, picture.Bytes, picture.Sha, ct);
                AtStep?.Invoke("written");
                await SwitchAsync(picture, relative, keep: true, ct);
                AtStep?.Invoke("switched");
                return;
            }
            catch (InboxDamagedException) { log.LogError("The inbox copy of asset {Asset} is damaged; it stays.", picture.Asset); }
        }
        else log.LogError("The inbox copy of asset {Asset} is missing.", picture.Asset);

        // the tree may hold it all the same (a database restored from before the move): then nothing is lost
        if (await tree.CheckAsync(root, wanted, picture.Bytes, picture.Sha, ct) is null) { await SwitchAsync(picture, wanted, keep: false, ct); return; }
        await db.ExecAsync("update assets set inbox_tries = inbox_tries + 1, copy_problem_since = coalesce(copy_problem_since, $2) where id = $1", ct, picture.Asset, clock.GetUtcNow());
    }

    private async Task SwitchAsync(Waiting picture, string relative, bool keep, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        if (await tx.ExecAsync("""
                update assets set path = $2, inbox_since = null, inbox_tries = 0, kept_since = $3, checked_at = null, copy_problem_since = null, copy_problem_told = false where id = $1 and inbox_since is not null
                """, ct, picture.Asset, relative, keep ? (DateTimeOffset?)clock.GetUtcNow() : null) == 1)
            await tx.ExecAsync("delete from tree_deletes where path = $1", ct, relative);
        else
            await tx.ExecAsync("insert into tree_deletes (path, bytes) values ($1, $2) on conflict (path) do nothing", ct, relative, picture.Bytes);       // the picture went meanwhile
        await tx.CommitAsync(ct);
    }

    /// <summary>Reads a moved file again. True when the picture went back to the inbox, to be moved anew.</summary>
    private async Task<bool> CheckAsync(string root, Kept copy, CancellationToken ct)
    {
        var found = await tree.CheckAsync(root, copy.Path, copy.Bytes, copy.Sha, ct);
        var now = clock.GetUtcNow();
        if (found is null)
        {
            if (copy.Since > now - InboxKeeper.KeepCopy) await db.ExecAsync("update assets set checked_at = $3 where id = $1 and kept_since = $2", ct, copy.Asset, copy.Since, now);
            else if (await db.ExecAsync("update assets set kept_since = null, checked_at = null where id = $1 and kept_since = $2", ct, copy.Asset, copy.Since) == 1) inbox.Delete(copy.Asset, copy.Type);
            return false;
        }
        log.LogError("A second read of asset {Asset} in the tree found it {Found}.", copy.Asset, found);
        var good = await WholeAsync(inbox.PathOf(copy.Asset, copy.Type), copy.Bytes, copy.Sha, ct);
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await tx.ExecAsync("insert into tree_rereads (asset, path, found, at) values ($1, $2, $3, $4)", ct, copy.Asset, copy.Path, found, now);
        // the file in the tree is left where it is: the move takes another name
        if (good) await tx.ExecAsync("update assets set path = null, inbox_since = $2, kept_since = null, checked_at = null where id = $1 and kept_since is not null", ct, copy.Asset, now);
        else await tx.ExecAsync("update assets set checked_at = null, copy_problem_since = coalesce(copy_problem_since, $2) where id = $1", ct, copy.Asset, now);
        await tx.CommitAsync(ct);
        return good;
    }

    private static async Task<bool> WholeAsync(string path, long bytes, byte[] sha, CancellationToken ct)
    {
        if (new FileInfo(path) is not { Exists: true } file || file.Length != bytes) return false;
        await using var content = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        return (await SHA256.HashDataAsync(content, ct)).AsSpan().SequenceEqual(sha);
    }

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

    /// <summary>Tells the administrators once about copies that are missing or damaged: one message for all that were found since the last one.</summary>
    private async Task TellAsync(CancellationToken ct)
    {
        var fresh = await db.QueryAsync("select id from assets where copy_problem_since is not null and not copy_problem_told", static r => r.GetGuid(0), ct);
        if (fresh.Count == 0) return;
        var total = (await db.QueryAsync("select count(*) from assets where copy_problem_since is not null", static r => r.GetInt64(0), ct))[0];
        var admins = await db.QueryAsync("""
            select u.id, coalesce((select value #>> '{}' from user_settings where user_id = u.id and key = 'lang'), (select value #>> '{}' from instance_settings where key = 'default_lang'))
            from users u where u.state = 'active' and 'admin' = any(u.roles)
            """, static r => (Id: r.GetGuid(0), Language: r.IsDBNull(1) ? null : r.GetString(1)), ct);
        foreach (var admin in admins)
        {
            var words = texts.For(admin.Language);
            string Word(string key) => WebUtility.HtmlDecode(Encoding.UTF8.GetString(words.Get(key)));
            await notifier.SendAsync(admin.Id, new NotificationDraft("photos.copy_problem", Word("photos.problem_title"),
                Word("photos.problem_body").Replace("{n}", total.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), "/sources", "danger", "copy-problem"), ct);
        }
        await db.ExecAsync("update assets set copy_problem_told = true where id = any($1)", ct, fresh.ToArray());
    }
}

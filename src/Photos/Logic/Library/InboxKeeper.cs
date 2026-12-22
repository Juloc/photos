using Base.Data;
using Npgsql;

namespace Photos.Library;

/// <summary>
/// What happens to the copies of the inbox, on the data disk alone (nothing here touches the tree): which may go, which have no row and are kept 30 days, which are missing or damaged, and how much room the inbox has, making some when an upload
/// needs it.
/// </summary>
public sealed class InboxKeeper(NpgsqlDataSource db, Inbox inbox, TimeProvider clock)
{
    /// <summary>A second read counts for letting a copy go early only when it was at least this long after the move.</summary>
    public static readonly TimeSpan FirstCheck = TimeSpan.FromHours(1);

    /// <summary>A copy stays at least this long after its move, and goes then only after another read of the tree.</summary>
    public static readonly TimeSpan KeepCopy = TimeSpan.FromDays(3);

    /// <summary>How long a copy that no row knows is kept, and how old its file must be before it is counted (an upload that is being stored has no row yet for a moment).</summary>
    public static readonly TimeSpan KeepOrphan = TimeSpan.FromDays(30), OrphanReady = TimeSpan.FromMinutes(10);

    private sealed record Row(Guid Id, bool Claimed, bool InTree);

    /// <summary>
    /// A copy goes only when its row says so: the picture is in the tree and nothing claims the copy (its second read passed, or an upload needed the room). A copy without a row, for one after a database was restored from a backup, is noted and kept
    /// 30 days from when it was first seen. Temporary files of uploads that never finished go after a day.
    /// </summary>
    public async Task CleanAsync(CancellationToken ct)
    {
        var copies = inbox.Copies().ToList();
        var rows = new Dictionary<Guid, Row>();
        foreach (var lot in copies.Chunk(2000))
            foreach (var row in await db.QueryAsync("select id, inbox_since is not null or kept_since is not null or copy_problem_since is not null, path is not null from assets where id = any($1)",
                         static r => new Row(r.GetGuid(0), r.GetBoolean(1), r.GetBoolean(2)), ct, lot.Select(c => c.Asset).ToArray()))
                rows[row.Id] = row;

        var claimed = new List<Guid>();
        var orphans = new List<(Guid Asset, long Bytes, DateTimeOffset Written)>();
        foreach (var (asset, path) in copies)
        {
            var row = rows.GetValueOrDefault(asset);
            if (row is { Claimed: true }) claimed.Add(asset);
            else if (row is { InTree: true }) File.Delete(path);
            else if (new FileInfo(path) is { Exists: true } file) orphans.Add((asset, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)));
        }

        var now = clock.GetUtcNow();
        await db.ExecAsync("delete from inbox_orphans where asset = any($1) or asset <> all($2)", ct, claimed.ToArray(), copies.Select(c => c.Asset).ToArray());
        if (orphans.Count > 0)
            await db.ExecAsync("insert into inbox_orphans (asset, bytes, written, seen) select t.asset, t.bytes, t.written, $4 from unnest($1::uuid[], $2::bigint[], $3::timestamptz[]) as t(asset, bytes, written) on conflict do nothing", ct,
                orphans.Select(o => o.Asset).ToArray(), orphans.Select(o => o.Bytes).ToArray(), orphans.Select(o => o.Written).ToArray(), now);
        foreach (var asset in await db.QueryAsync("delete from inbox_orphans where seen <= $1 returning asset", static r => r.GetGuid(0), ct, now - KeepOrphan))
            if (inbox.Find(asset) is { } old) File.Delete(old);
        inbox.CleanTmp(now);
    }

    /// <summary>Notes the waiting pictures whose copy is not there or has another size, without asking the drive.</summary>
    public async Task LookAtCopiesAsync(CancellationToken ct)
    {
        var waiting = await db.QueryAsync("select id, media_type, bytes from assets where inbox_since is not null and copy_problem_since is null order by inbox_since limit 5000",
            static r => (Id: r.GetGuid(0), Type: r.GetString(1), Bytes: r.GetInt64(2)), ct);
        var bad = waiting.Where(w => new FileInfo(inbox.PathOf(w.Id, w.Type)) is var file && (!file.Exists || file.Length != w.Bytes)).Select(w => w.Id).ToArray();
        if (bad.Length > 0) await db.ExecAsync("update assets set copy_problem_since = $2 where id = any($1) and inbox_since is not null", ct, bad, clock.GetUtcNow());
    }

    /// <summary>How much the inbox still takes, and the copies to delete once the transaction is committed.</summary>
    public sealed record Room(long Bytes, IReadOnlyList<(Guid Asset, string Type)> Free);

    /// <summary>
    /// The room for <paramref name="need"/> bytes. Waiting and kept copies count to the limit. When there is too little, the oldest kept copies whose second read passed at least an hour after the move let go (never one without such a read);
    /// the caller deletes their files after the commit (<see cref="Delete"/>).
    /// </summary>
    public async Task<Room> MakeRoomAsync(SqlTx tx, long need, long limit, CancellationToken ct)
    {
        var used = (await tx.QueryAsync("select coalesce(sum(bytes), 0)::bigint from assets where inbox_since is not null or kept_since is not null", static r => r.GetInt64(0), ct))[0];
        var disk = inbox.FreeOnDisk() - Inbox.KeepFree;
        var room = Math.Min(limit - used, disk);
        var free = new List<(Guid Asset, string Type)>();
        if (room >= need) return new(Math.Max(0, room), free);
        var checkedCopies = await tx.QueryAsync("select id, media_type, bytes from assets where kept_since is not null and checked_at >= kept_since + $1 and copy_problem_since is null order by kept_since, id limit 5000 for update skip locked",
            static r => (Id: r.GetGuid(0), Type: r.GetString(1), Bytes: r.GetInt64(2)), ct, FirstCheck);
        foreach (var copy in checkedCopies)
        {
            if (room >= need) break;
            free.Add((copy.Id, copy.Type));
            used -= copy.Bytes;
            disk += copy.Bytes;
            room = Math.Min(limit - used, disk);
        }
        if (free.Count > 0) await tx.ExecAsync("update assets set kept_since = null, checked_at = null where id = any($1)", ct, free.Select(f => f.Asset).ToArray());
        return new(Math.Max(0, room), free);
    }

    /// <summary>Deletes the copies that <see cref="MakeRoomAsync"/> let go. One that stays behind (a crash in between) goes with the next clean-up.</summary>
    public void Delete(Room room)
    {
        foreach (var (asset, type) in room.Free) inbox.Delete(asset, type);
    }
}

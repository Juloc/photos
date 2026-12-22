using Base.Data;
using Base.Web;

namespace Photos.Library;

/// <summary>The writes of the library that take more than one statement (a transaction is the caller's, SVC-01). Every statement names the person (DATA-03).</summary>
public static class PhotoWrites
{
    /// <summary>SQL: the person of the library row <c>li</c> has this picture in a folder that is read in place (also when the file is missing now). Such a picture is hidden, never deleted: a later read must find the row and leave it alone.</summary>
    public const string InMyFolder = "exists (select 1 from asset_files f join sources s on s.id = f.source where f.asset = li.asset and s.person = li.person)";

    /// <summary>
    /// Stores a draft for a person. The same bytes (the same hash) are one asset: the second upload only adds the person's row (and takes the photo out of their bin or out of hiding). A new asset gets its path in the tree, the file is moved
    /// into place (atomically, same file system) and the job "derive" is queued, all inside the caller's transaction: the file moves before the commit, and a failed commit leaves at most a file that the next upload of the same bytes adopts.
    /// A picture that so far lies only in folders that are read in place gets the uploaded bytes as its own place in the tree: what a person uploaded stays when a folder or a source goes.
    /// </summary>
    public static async ValueTask<UploadedPhoto> SaveAsync(SqlTx tx, Guid person, PhotoDraft d, TimeZoneInfo zone, OriginalsRoot root, Jobs jobs, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (shownAt, fromFile) = ShownAt(d.TakenLocal, FileTimes.Wall(d.FileTime, zone, now), now);
        for (var attempt = 0; ; attempt++)
        {
            var existing = await tx.QueryAsync("select id, path is not null, derived_at is not null from assets where sha256 = $1 for no key update", static r => (Id: r.GetGuid(0), InTree: r.GetBoolean(1), Derived: r.GetBoolean(2)), ct, d.Sha256);
            var duplicate = existing.Count == 1;
            var asset = duplicate ? existing[0].Id : Guid.CreateVersion7();
            if (!duplicate || !existing[0].InTree)
            {
                var relative = OriginalPaths.Free(root.Path, OriginalPaths.Relative(d.TakenLocal, d.Sha256, d.MediaType), d.Bytes);
                if (!duplicate)
                {
                    if (!await InsertAssetAsync(tx, asset, relative, AssetFacts.Of(d), ct)) { if (attempt < 2) continue; throw new InvalidOperationException("The asset could not be stored."); }
                }
                else await tx.ExecAsync("update assets set path = $2 where id = $1", ct, asset, relative);
                var target = OriginalPaths.Resolve(root.Path, relative)!;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target)) File.Delete(d.TmpPath); else File.Move(d.TmpPath, target);
                if (!duplicate || !existing[0].Derived) await jobs.QueueAsync(tx, "derive", asset.ToString(), null, null, ct);
            }
            else if (File.Exists(d.TmpPath)) File.Delete(d.TmpPath);
            var item = Guid.CreateVersion7();
            var rows = await tx.QueryAsync("""
                insert into library_items (id, person, asset, file_name, shown_at, added_at, day_from_file) values ($1, $2, $3, $4, $5, $6, $7)
                on conflict (person, asset) do update set deleted_at = null, hidden_at = null, removed_at = null, source = 'upload'
                returning id
                """, static r => r.GetGuid(0), ct, item, person, asset, d.FileName, shownAt, now, fromFile);
            return new UploadedPhoto(asset, rows[0], duplicate);
        }
    }

    /// <summary>Where a picture stands in the timeline: the day taken (the camera's clock), else the time of its file, else the day it was added. <c>FromFile</c> says that it is the file's.</summary>
    public static (DateTime At, bool FromFile) ShownAt(DateTime? takenLocal, DateTime? fileWall, DateTimeOffset now) =>
        OriginalPaths.IsDay(takenLocal) ? (DateTime.SpecifyKind(takenLocal!.Value, DateTimeKind.Unspecified), false)
        : fileWall is { } wall ? (wall, true)
        : (DateTime.SpecifyKind(now.UtcDateTime, DateTimeKind.Unspecified), false);

    /// <summary>The asset row of a picture, with a path in the tree or none (a picture of a folder that is read in place). False when the same bytes got a row meanwhile.</summary>
    public static async ValueTask<bool> InsertAssetAsync(SqlTx tx, Guid asset, string? path, AssetFacts f, CancellationToken ct)
    {
        var dated = OriginalPaths.IsDay(f.TakenLocal);
        return await tx.ExecAsync("""
            insert into assets (id, sha256, path, media_type, bytes, width, height, taken_local, taken_offset, taken_at, lat, lon, camera, lens, orientation)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15) on conflict (sha256) do nothing
            """, ct, asset, f.Sha256, path, f.MediaType, f.Bytes, f.Width, f.Height,
            dated ? DateTime.SpecifyKind(f.TakenLocal!.Value, DateTimeKind.Unspecified) : null,
            f.Offset is { } o ? (int)o.TotalMinutes : null,
            dated && f.Offset is { } off ? new DateTimeOffset(f.TakenLocal!.Value, off).UtcDateTime : null,
            f.Latitude, f.Longitude, f.Camera, f.Lens, f.Orientation is { } ori ? (short)ori : null) == 1;
    }

    /// <summary>How long a picture an AI removed from the bin can still be brought back (TOOL-06), and the least time it then has in the bin.</summary>
    public static readonly TimeSpan KeepRemoved = TimeSpan.FromDays(7);

    /// <summary>
    /// The purge (nightly, and after "delete now"): rows that went into the bin 30 days ago or earlier go, and rows an AI removed from the bin 7 days ago or earlier (those are not measured by the 30 days), except those of a picture from a folder, which are
    /// hidden for good (the file is never touched); then every asset that no row holds and no folder has goes with its original of the tree and its derived files. Returns how many assets were removed. Nothing below the sources root is ever opened here.
    /// </summary>
    public static async Task<int> PurgeAsync(Npgsql.NpgsqlDataSource db, OriginalsRoot root, DerivedCache cache, DateTimeOffset now, CancellationToken ct)
    {
        const string Due = "li.deleted_at is not null and li.hidden_at is null and case when li.removed_at is null then li.deleted_at <= $1 else li.removed_at <= $2 end";
        await db.ExecAsync("update library_items li set hidden_at = $3 where " + Due + " and " + InMyFolder, ct, now - Bin.Keep, now - KeepRemoved, now);
        await db.ExecAsync("delete from library_items li where " + Due, ct, now - Bin.Keep, now - KeepRemoved);
        var gone = await db.InTransactionAsync(async (conn, tx) =>
        {
            var rows = new List<(Guid Id, string? Path, byte[] Sha)>();
            // the assets nobody holds, locked so that an upload or a read that is adding a row to one waits or is skipped (it takes a lock first)
            await using (var cmd = conn.Cmd(tx, "select a.id, a.path, a.sha256 from assets a where not exists (select 1 from library_items li where li.asset = a.id) and not exists (select 1 from asset_files f where f.asset = a.id) for update skip locked"))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) rows.Add((r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetFieldValue<byte[]>(2)));
            foreach (var (id, _, _) in rows) await conn.ExecAsync(tx, "delete from assets where id = $1", ct, id);
            return rows;
        }, ct);
        foreach (var (_, path, sha) in gone)
        {
            if (path is not null && OriginalPaths.Resolve(root.Path, path) is { } full && File.Exists(full)) File.Delete(full);
            cache.RemoveAll(sha);
        }
        return gone.Count;
    }
}

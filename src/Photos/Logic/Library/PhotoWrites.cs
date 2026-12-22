using Base.Data;
using Base.Web;

namespace Photos.Library;

/// <summary>The writes of the library that take more than one statement (a transaction is the caller's, SVC-01). Every statement names the person (DATA-03).</summary>
public static class PhotoWrites
{
    /// <summary>
    /// Stores a draft for a person. The same bytes (the same hash) are one asset: the second upload only adds the person's row (and takes the photo out of their bin when it was in it). A new asset gets its path in the tree, the file is moved
    /// into place (atomically, same file system) and the job "derive" is queued, all inside the caller's transaction: the file moves before the commit, and a failed commit leaves at most a file that the next upload of the same bytes adopts.
    /// </summary>
    public static async ValueTask<UploadedPhoto> SaveAsync(SqlTx tx, Guid person, PhotoDraft d, OriginalsRoot root, Jobs jobs, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var shown = OriginalPaths.IsDay(d.TakenLocal) ? d.TakenLocal!.Value : now.UtcDateTime;
        var shownAt = DateTime.SpecifyKind(shown, DateTimeKind.Unspecified);
        for (var attempt = 0; ; attempt++)
        {
            var existing = await tx.QueryAsync("select id from assets where sha256 = $1 for share", static r => r.GetGuid(0), ct, d.Sha256);
            var duplicate = existing.Count == 1;
            var asset = duplicate ? existing[0] : Guid.CreateVersion7();
            if (!duplicate)
            {
                var relative = OriginalPaths.Free(root.Path, OriginalPaths.Relative(d.TakenLocal, d.Sha256, d.MediaType), d.Bytes);
                var inserted = await tx.ExecAsync("""
                    insert into assets (id, sha256, path, media_type, bytes, width, height, taken_local, taken_offset, taken_at, lat, lon, camera, lens, orientation)
                    values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15) on conflict (sha256) do nothing
                    """, ct, asset, d.Sha256, relative, d.MediaType, d.Bytes, d.Width, d.Height,
                    OriginalPaths.IsDay(d.TakenLocal) ? DateTime.SpecifyKind(d.TakenLocal!.Value, DateTimeKind.Unspecified) : null,
                    d.Offset is { } o ? (int)o.TotalMinutes : null,
                    OriginalPaths.IsDay(d.TakenLocal) && d.Offset is { } off ? new DateTimeOffset(d.TakenLocal!.Value, off).UtcDateTime : null,
                    d.Latitude, d.Longitude, d.Camera, d.Lens, d.Orientation is { } ori ? (short)ori : null);
                if (inserted == 0) { if (attempt < 2) continue; throw new InvalidOperationException("The asset could not be stored."); }
                var target = OriginalPaths.Resolve(root.Path, relative)!;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target)) File.Delete(d.TmpPath); else File.Move(d.TmpPath, target);
                await jobs.QueueAsync(tx, "derive", asset.ToString(), null, null, ct);
            }
            else if (File.Exists(d.TmpPath)) File.Delete(d.TmpPath);
            var item = Guid.CreateVersion7();
            var rows = await tx.QueryAsync("""
                insert into library_items (id, person, asset, file_name, shown_at, added_at) values ($1, $2, $3, $4, $5, $6)
                on conflict (person, asset) do update set deleted_at = null
                returning id
                """, static r => r.GetGuid(0), ct, item, person, asset, d.FileName, shownAt, now);
            return new UploadedPhoto(asset, rows[0], duplicate);
        }
    }

    /// <summary>
    /// The purge (nightly, and after "delete now"): rows that went into the bin 30 days ago or earlier go; then every asset that no row holds goes with its original and its derived files. Returns how many assets were removed. The files
    /// are removed after their rows are gone, and only for assets whose row was deleted here: a file that a library still holds is never touched.
    /// </summary>
    public static async Task<int> PurgeAsync(Npgsql.NpgsqlDataSource db, OriginalsRoot root, DerivedCache cache, DateTimeOffset now, CancellationToken ct)
    {
        await db.ExecAsync("delete from library_items where deleted_at is not null and deleted_at <= $1", ct, now - Bin.Keep);
        var gone = await db.InTransactionAsync(async (conn, tx) =>
        {
            var rows = new List<(Guid Id, string Path, byte[] Sha)>();
            // the assets nobody holds, locked so that an upload that is adding a row to one waits or is skipped (it takes a share lock first)
            await using (var cmd = conn.Cmd(tx, "select a.id, a.path, a.sha256 from assets a where not exists (select 1 from library_items li where li.asset = a.id) for update skip locked"))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) rows.Add((r.GetGuid(0), r.GetString(1), r.GetFieldValue<byte[]>(2)));
            foreach (var (id, _, _) in rows) await conn.ExecAsync(tx, "delete from assets where id = $1", ct, id);
            return rows;
        }, ct);
        foreach (var (_, path, sha) in gone)
        {
            if (OriginalPaths.Resolve(root.Path, path) is { } full && File.Exists(full)) File.Delete(full);
            cache.RemoveAll(sha);
        }
        return gone.Count;
    }
}

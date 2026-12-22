using System.Text.Json;
using Base.Data;
using Base.Web;
using Base.Web.Images;
using Microsoft.Extensions.Logging;
using Npgsql;
using Photos.Sources;

namespace Photos.Library;

/// <summary>
/// Makes small pictures again that are gone (a lost cache), when a person presses for it: an upload makes its own, and no page view ever starts this. From the inbox copy when there is one, else from a copy of the file of the tree (through its
/// gate). Pictures of folders that are read in place come back with "read now". A part at a time.
/// </summary>
public sealed class PictureRebuild(NpgsqlDataSource db, Inbox inbox, OriginalsTree tree, DerivedCache cache, Jobs jobs, ILogger<PictureRebuild> log)
{
    public const string JobKind = "rebuild";

    private static readonly TimeSpan Lot = TimeSpan.FromSeconds(20);
    private const int Most = 200;

    private sealed record Picture(Guid Asset, string? Path, byte[] Sha, string Type, string? Edit, string? Marker);

    /// <summary>The key of the job of a person, or of everybody: one runs at a time.</summary>
    public static string KeyStart(Guid? person) => (person?.ToString("N") ?? "all") + ":";

    public async Task RunAsync(RebuildJob job, CancellationToken ct)
    {
        var rows = await db.QueryAsync($"""
            select a.id, a.path, a.sha256, a.media_type, li.edit::text, (select marker from originals_tree where id = 1)
            from assets a join library_items li on li.asset = a.id
            where a.id in (select a2.id from assets a2 where a2.id > $1 and (a2.path is not null or a2.inbox_since is not null)
                             and ($2::uuid is null or exists (select 1 from library_items l2 where l2.asset = a2.id and l2.person = $2)) order by a2.id limit $3)
              and ($2::uuid is null or li.person = $2)
            group by a.id, li.edit order by a.id
            """, static r => new Picture(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetFieldValue<byte[]>(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)),
            ct, job.After, job.Person, Most);
        if (rows.Count == 0) return;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var after = job.After;
        foreach (var asset in rows.GroupBy(r => r.Asset))
        {
            if (started.Elapsed > Lot) break;
            foreach (var picture in asset) await MakeAsync(picture, ct);
            after = asset.Key;
        }
        var next = job with { After = after, Part = job.Part + 1 };
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await jobs.QueueAsync(tx, JobKind, KeyStart(job.Person) + next.Part, next, null, ct);
        await tx.CommitAsync(ct);
    }

    private async Task MakeAsync(Picture picture, CancellationToken ct)
    {
        if (cache.Exists(picture.Sha, DerivedCache.Tile, picture.Edit) && cache.Exists(picture.Sha, DerivedCache.View, picture.Edit)) return;
        ImageEdit? edit = picture.Edit is null ? null : JsonSerializer.Deserialize<ImageEdit>(picture.Edit, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var temporary = "";
        try
        {
            var full = inbox.PathOf(picture.Asset, picture.Type);
            if (!File.Exists(full))
            {
                if (picture.Path is null) return;
                var original = await tree.OpenAsync(picture.Path, picture.Marker, ct);
                if (original.Unreachable) throw new SourceUnreachableException();       // the job is tried again later
                if (original.Content is not { } content) { log.LogWarning("The original of asset {Asset} is missing.", picture.Asset); return; }
                inbox.Ensure();
                temporary = full = System.IO.Path.Combine(inbox.TmpDir, Guid.NewGuid().ToString("N") + ".derive");
                await using (content)
                await using (var to = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                    await content.CopyToAsync(to, ct);
            }
            if (await cache.MakeAsync(picture.Sha, full, picture.Edit, edit, ct) is { } refused) log.LogWarning("Asset {Asset} gets no derived files: {Reason}", picture.Asset, refused);
            else await db.ExecAsync("update assets set derived_at = now() where id = $1", ct, picture.Asset);
        }
        finally { if (temporary.Length > 0 && File.Exists(temporary)) File.Delete(temporary); }
    }
}

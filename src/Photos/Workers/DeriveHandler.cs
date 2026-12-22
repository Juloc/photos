using System.Text.Json;
using Base.Data;
using Base.Web;
using Base.Web.Images;
using Microsoft.Extensions.Logging;
using Npgsql;
using Photos.Sources;

namespace Photos.Library;

/// <summary>
/// The job "derive": makes the tile (256 px) and the viewer copy (1600 px) of an asset as WebP in the cache, with the stored edit of the payload, then marks the asset; an upload makes them itself, this is for one whose small pictures are gone.
/// From the inbox, or from a copy of the file of the tree (through its gate, so a drive that does not answer is tried again later). Safe to run twice. A picture that cannot be decoded is logged and left without (the page keeps its placeholder).
/// </summary>
public sealed class DeriveHandler(NpgsqlDataSource db, Inbox inbox, OriginalsTree tree, DerivedCache cache, ILogger<DeriveHandler> log) : IJobHandler
{
    public string Kind => "derive";

    public async Task RunAsync(JobContext job, CancellationToken ct)
    {
        if (!Guid.TryParse(job.Key, out var asset)) return;
        var rows = await db.QueryAsync("select path, sha256, inbox_since is not null, media_type, (select marker from originals_tree where id = 1) from assets where id = $1",
            static r => (Path: r.IsDBNull(0) ? null : r.GetString(0), Sha: r.GetFieldValue<byte[]>(1), InInbox: r.GetBoolean(2), Type: r.GetString(3), Marker: r.IsDBNull(4) ? null : r.GetString(4)), ct, asset);
        if (rows.Count == 0) return;                      // the asset was purged meanwhile
        var row = rows[0];
        string? editJson = null;
        ImageEdit? edit = null;
        if (job.Payload.ValueKind == JsonValueKind.Object && job.Payload.TryGetProperty("edit", out var e) && e.ValueKind == JsonValueKind.Object)
        {
            editJson = e.GetRawText();
            edit = e.Deserialize<ImageEdit>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        var copy = "";
        try
        {
            string full;
            if (row.InInbox) full = inbox.PathOf(asset, row.Type);
            else if (row.Path is null) return;             // a picture of a folder: the job that reads the folder makes its small pictures, nothing else reads the drive
            else
            {
                var original = await tree.OpenAsync(row.Path, row.Marker, ct);
                if (original.Unreachable) throw new SourceUnreachableException();
                if (original.Content is not { } content) { log.LogWarning("The original of asset {Asset} is missing.", asset); return; }
                inbox.Ensure();
                copy = full = Path.Combine(inbox.TmpDir, Guid.NewGuid().ToString("N") + ".derive");
                await using (content)
                await using (var to = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                    await content.CopyToAsync(to, ct);
            }
            if (!File.Exists(full)) { log.LogWarning("The original of asset {Asset} is missing.", asset); return; }
            if (await cache.MakeAsync(row.Sha, full, editJson, edit, ct) is { } refused)
            {
                if (refused is ImageRefusal.TooSlow or ImageRefusal.Unavailable) throw new InvalidOperationException($"The derived files could not be made: {refused}.");       // tried again
                log.LogWarning("Asset {Asset} gets no derived files: {Reason}", asset, refused);
                return;
            }
        }
        finally { if (copy.Length > 0 && File.Exists(copy)) File.Delete(copy); }
        await db.ExecAsync("update assets set derived_at = now() where id = $1", ct, asset);
    }
}

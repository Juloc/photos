using System.Text.Json;
using Base.Data;
using Base.Web;
using Base.Web.Images;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Photos.Library;

/// <summary>The job "derive": makes the tile (256 px) and the viewer copy (1600 px) of an asset as WebP in the cache, with the stored edit of the payload, then marks the asset. Safe to run twice. A picture that cannot be decoded is logged and left without (the page keeps its placeholder).</summary>
public sealed class DeriveHandler(NpgsqlDataSource db, OriginalsRoot root, DerivedCache cache, ILogger<DeriveHandler> log) : IJobHandler
{
    public string Kind => "derive";

    public async Task RunAsync(JobContext job, CancellationToken ct)
    {
        if (!Guid.TryParse(job.Key, out var asset)) return;
        var rows = await db.QueryAsync("select path, sha256 from assets where id = $1", static r => (Path: r.IsDBNull(0) ? null : r.GetString(0), Sha: r.GetFieldValue<byte[]>(1)), ct, asset);
        if (rows.Count == 0) return;                      // the asset was purged meanwhile
        var row = rows[0];
        if (row.Path is null) return;                     // a picture of a folder: the job that reads the folder makes its small pictures, nothing else reads the drive
        var full = OriginalPaths.Resolve(root.Path, row.Path);
        if (full is null || !File.Exists(full)) { log.LogWarning("The original of asset {Asset} is missing.", asset); return; }
        string? editJson = null;
        ImageEdit? edit = null;
        if (job.Payload.ValueKind == JsonValueKind.Object && job.Payload.TryGetProperty("edit", out var e) && e.ValueKind == JsonValueKind.Object)
        {
            editJson = e.GetRawText();
            edit = e.Deserialize<ImageEdit>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        try
        {
            var made = await ImageDerivatives.WebpAsync(full, DerivedCache.Sides, edit, null, ct);
            foreach (var (side, bytes) in made) await cache.WriteAsync(row.Sha, side, editJson, bytes, ct);
        }
        catch (ImageRefusedException refused) when (refused.Reason is ImageRefusal.TooLarge or ImageRefusal.Unreadable or ImageRefusal.NotAllowed or ImageRefusal.BadEdit)
        {
            log.LogWarning("Asset {Asset} gets no derived files: {Reason}", asset, refused.Reason);
            return;
        }
        await db.ExecAsync("update assets set derived_at = now() where id = $1", ct, asset);
    }
}

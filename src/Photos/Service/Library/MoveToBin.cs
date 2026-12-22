using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>Moves the caller's pictures to the bin for 30 days (no question: the toast has Undo). The rows stay; the purge removes them later, or only hides one that is in a folder: the answer says whether one is.</summary>
[Tool]
public sealed class MoveToBin(TimeProvider clock) : Service<PhotosInput, Binned>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Undo = typeof(UndoChange) };

    protected override Error? Validate(PhotosInput input)
    {
        var v = new Validator();
        Inputs.Photos(v, "photos", input.Photos, Albums.AlbumLimits.MaxPerCall);
        return v.Error;
    }

    protected override async ValueTask<Result<Binned>> Run(Call<PhotosInput> c)
    {
        var photos = c.In.Photos.Distinct().ToArray();
        var rows = await c.Tx.QueryAsync($"update library_items li set deleted_at = $3 where li.person = $1 and li.asset = any($2) and li.deleted_at is null returning li.id, li.deleted_at::text, {PhotoWrites.InMyFolder}",
            static r => (Item: r.GetGuid(0), At: r.GetString(1), Folder: r.GetBoolean(2)), c.Ct, c.UserId, photos, clock.GetUtcNow());
        if (rows.Count != photos.Length) return Error.NotFound();
        var step = await UndoSteps.KeepAsync(c, "bin", new JsonObject { ["at"] = rows[0].At, ["items"] = UndoSteps.List(rows.Select(r => r.Item.ToString())) },
            "photo", photos[0], new JsonObject { ["bin"] = false, ["photos"] = rows.Count }, new JsonObject { ["bin"] = true });
        return new Binned(step, rows.Count, rows.Any(r => r.Folder));
    }
}

/// <summary>Takes the caller's pictures out of the bin, within 30 days.</summary>
[Tool]
public sealed class RestoreFromBin(TimeProvider clock) : Service<PhotosInput, Changed>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Undo = typeof(UndoChange) };

    protected override Error? Validate(PhotosInput input)
    {
        var v = new Validator();
        Inputs.Photos(v, "photos", input.Photos, Albums.AlbumLimits.MaxPerCall);
        return v.Error;
    }

    protected override async ValueTask<Result<Changed>> Run(Call<PhotosInput> c)
    {
        var photos = c.In.Photos.Distinct().ToArray();
        var rows = await c.Tx.QueryAsync("select id, deleted_at::text from library_items where person = $1 and asset = any($2) and deleted_at is not null and hidden_at is null and removed_at is null and deleted_at > $3 for update",
            static r => (Item: r.GetGuid(0), At: r.GetString(1)), c.Ct, c.UserId, photos, clock.GetUtcNow() - Base.Data.Bin.Keep);
        if (rows.Count != photos.Length) return Error.NotFound();
        await c.Tx.ExecAsync("update library_items set deleted_at = null where person = $1 and id = any($2)", c.Ct, c.UserId, rows.Select(r => r.Item).ToArray());
        var kept = new JsonArray([.. rows.Select(r => (JsonNode)new JsonObject { ["item"] = r.Item.ToString(), ["at"] = r.At })]);
        var step = await UndoSteps.KeepAsync(c, "restore", new JsonObject { ["items"] = kept }, "photo", photos[0], new JsonObject { ["bin"] = true, ["photos"] = rows.Count }, new JsonObject { ["bin"] = false });
        return new Changed(step, rows.Count);
    }
}

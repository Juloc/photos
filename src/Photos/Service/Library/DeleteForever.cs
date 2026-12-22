using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>
/// Removes pictures that are in the caller's bin for good, now: the row goes, and the purge job (queued here) removes the asset and its files when no other library holds it. A picture of a folder is only hidden: the file is never touched,
/// and the row stays so that a later read does not bring it back. Only pictures in the bin; anything else is 404. It cannot be undone (<c>NoUndo</c>), so an AI needs the person's yes for every call.
/// </summary>
[Tool]
public sealed class DeleteForever(Jobs jobs, TimeProvider clock) : Service<PhotosInput, DeletedForGood>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Danger = Danger.Dangerous, NoUndo = true };

    protected override Error? Validate(PhotosInput input)
    {
        var v = new Validator();
        Inputs.Photos(v, "photos", input.Photos, Albums.AlbumLimits.MaxPerCall);
        return v.Error;
    }

    protected override async ValueTask<Result<DeletedForGood>> Run(Call<PhotosInput> c)
    {
        var photos = c.In.Photos.Distinct().ToArray();
        var hidden = await c.Tx.ExecAsync("update library_items li set hidden_at = $3 where li.person = $1 and li.asset = any($2) and li.deleted_at is not null and li.hidden_at is null and " + PhotoWrites.InMyFolder,
            c.Ct, c.UserId, photos, clock.GetUtcNow());
        var deleted = await c.Tx.ExecAsync("delete from library_items li where li.person = $1 and li.asset = any($2) and li.deleted_at is not null and li.hidden_at is null and not " + PhotoWrites.InMyFolder, c.Ct, c.UserId, photos);
        if (hidden + deleted != photos.Length) return Error.NotFound();
        if (deleted > 0) await jobs.QueueAsync(c.Tx, "purge", "now-" + Guid.CreateVersion7(), null, null, c.Ct);
        c.Changed("delete", "photo", photos[0].ToString("D"), new JsonObject { ["photos"] = photos.Length, ["hidden"] = hidden }, null);
        return new DeletedForGood(deleted, hidden);
    }
}

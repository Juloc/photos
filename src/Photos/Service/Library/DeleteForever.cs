using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>
/// Removes pictures that are in the caller's bin for good. From the page (a person's own button) it happens now: the row goes, and the purge job (queued here) removes the asset and its files when no other library holds it; a picture of a folder is only
/// hidden: the file is never touched, and the row stays so that a later read does not bring it back. Through the tool door (an AI, TOOL-06) the pictures leave the bin at once, but their rows and files stay for 7 more days and the person can bring them
/// back into the bin from "what my AI did" (<see cref="RestoreDeleted"/>); the nightly purge finishes it after that. Only pictures in the bin; anything else is 404.
/// </summary>
[Tool]
public sealed class DeleteForever(Jobs jobs, TimeProvider clock) : Service<PhotosInput, DeletedForGood>
{
    public const string Entity = "photo";

    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Danger = Danger.Dangerous, Restore = typeof(RestoreDeleted) };

    protected override Error? Validate(PhotosInput input)
    {
        var v = new Validator();
        Inputs.Photos(v, "photos", input.Photos, Albums.AlbumLimits.MaxPerCall);
        return v.Error;
    }

    protected override async ValueTask<Result<DeletedForGood>> Run(Call<PhotosInput> c)
    {
        var photos = c.In.Photos.Distinct().ToArray();
        return c.Recording ? await LaterAsync(c, photos) : await NowAsync(c, photos);
    }

    private async ValueTask<Result<DeletedForGood>> NowAsync(Call<PhotosInput> c, Guid[] photos)
    {
        const string InTheBin = "li.person = $1 and li.asset = any($2) and li.deleted_at is not null and li.hidden_at is null and li.removed_at is null";
        var hidden = await c.Tx.ExecAsync("update library_items li set hidden_at = $3 where " + InTheBin + " and " + PhotoWrites.InMyFolder, c.Ct, c.UserId, photos, clock.GetUtcNow());
        var deleted = await c.Tx.ExecAsync("delete from library_items li where " + InTheBin + " and not " + PhotoWrites.InMyFolder, c.Ct, c.UserId, photos);
        if (hidden + deleted != photos.Length) return Error.NotFound();
        if (deleted > 0) await jobs.QueueAsync(c.Tx, "purge", "now-" + Guid.CreateVersion7(), null, null, c.Ct);
        return new DeletedForGood(deleted, hidden);
    }

    private async ValueTask<Result<DeletedForGood>> LaterAsync(Call<PhotosInput> c, Guid[] photos)
    {
        var rows = await c.Tx.QueryAsync($"""
            update library_items li set removed_at = $3 where li.person = $1 and li.asset = any($2) and li.deleted_at is not null and li.hidden_at is null and li.removed_at is null
            returning li.id, li.removed_at::text, {PhotoWrites.InMyFolder}
            """, static r => (Item: r.GetGuid(0), At: r.GetString(1), Folder: r.GetBoolean(2)), c.Ct, c.UserId, photos, clock.GetUtcNow());
        if (rows.Count != photos.Length) return Error.NotFound();
        // what the person's "Restore" needs: which rows, and the moment (a later delete of the same rows is another one)
        c.Archive(Entity, photos[0].ToString("D"), new JsonObject { ["at"] = rows[0].At, ["items"] = UndoSteps.List(rows.Select(r => r.Item.ToString())) });
        var hidden = rows.Count(r => r.Folder);
        return new DeletedForGood(rows.Count - hidden, hidden);
    }
}

/// <summary>
/// The person's "Restore" of a delete for good that their AI made: the pictures are in the bin again. Nothing is left of a delete after 7 days, so then it answers with an error. A picture that would be due for the 30-day purge gets 7 more days in the bin,
/// so it cannot go the very night it came back.
/// </summary>
[NoTool("an AI never restores for itself (TOOL-06)")]
public sealed class RestoreDeleted(TimeProvider clock) : Service<AiArchived, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<None>> Run(Call<AiArchived> c)
    {
        if (c.In.Entity != DeleteForever.Entity) return Error.NotFound();
        using var row = JsonDocument.Parse(c.In.Json);
        var items = row.RootElement.GetProperty("items").EnumerateArray().Select(i => Guid.Parse(i.GetString()!)).ToArray();
        var least = clock.GetUtcNow() - Base.Data.Bin.Keep + PhotoWrites.KeepRemoved;
        var back = await c.Tx.ExecAsync("update library_items set removed_at = null, deleted_at = greatest(deleted_at, $4) where person = $1 and id = any($2) and removed_at = $3::text::timestamptz and hidden_at is null and deleted_at is not null",
            c.Ct, c.UserId, items, row.RootElement.GetProperty("at").GetString(), least);
        return back > 0 ? new None() : PhotoErrors.Refused(PhotoErrors.Gone);
    }
}

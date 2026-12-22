using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Base.Web;
using Photos.Library;

namespace Photos.Albums;

/// <param name="Album">The album.</param><param name="Title">Its new name.</param>
public sealed record RenameAlbumInput(Guid Album, string Title);

/// <summary>Gives an album of the person another name; one that is not theirs is 404.</summary>
[Tool]
public sealed class RenameAlbum : Service<RenameAlbumInput, Changed>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Undo = typeof(UndoChange) };

    protected override Error? Validate(RenameAlbumInput input)
    {
        var v = new Validator();
        v.Text("title", input.Title, AlbumLimits.MaxTitle);
        return v.Error;
    }

    protected override async ValueTask<Result<Changed>> Run(Call<RenameAlbumInput> c)
    {
        if (await AlbumWrites.OwnAsync(c.Tx, c.UserId, c.In.Album, c.Ct) is not { } album) return Error.NotFound();
        var title = c.In.Title.Trim();
        if (title == album.Title) return c.Recording ? PhotoErrors.Refused(PhotoErrors.Unchanged) : new Changed(Guid.Empty, 0);
        await c.Tx.ExecAsync("update albums set title = $3, changed = now() where id = $2 and owner = $1", c.Ct, c.UserId, c.In.Album, title);
        var step = await UndoSteps.KeepAsync(c, "album_rename", new JsonObject { ["album"] = c.In.Album.ToString(), ["old"] = album.Title, ["new"] = title },
            "album", c.In.Album, new JsonObject { ["title"] = album.Title }, new JsonObject { ["title"] = title });
        return new Changed(step, 1);
    }
}

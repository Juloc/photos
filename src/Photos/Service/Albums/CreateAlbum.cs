using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Base.Web;
using Photos.Library;

namespace Photos.Albums;

/// <param name="Title">The name of the album.</param><param name="Photos">Pictures of the person to put in at once.</param>
public sealed record CreateAlbumInput(string Title, Guid[]? Photos = null);

/// <summary>Makes an album of the person, empty or with some of their own pictures.</summary>
[Tool(Main = true)]
public sealed class CreateAlbum : Service<CreateAlbumInput, AlbumMade>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Undo = typeof(UndoChange) };

    protected override Error? Validate(CreateAlbumInput input)
    {
        var v = new Validator();
        v.Text("title", input.Title, AlbumLimits.MaxTitle);
        if (input.Photos is { Length: > 0 }) Inputs.Photos(v, "photos", input.Photos, AlbumLimits.MaxPerCall);
        return v.Error;
    }

    protected override async ValueTask<Result<AlbumMade>> Run(Call<CreateAlbumInput> c)
    {
        var title = c.In.Title.Trim();
        var count = await c.Tx.QueryAsync("select count(*) from albums where owner = $1", static r => r.GetInt64(0), c.Ct, c.UserId);
        if (count[0] >= AlbumLimits.MaxAlbums) return PhotoErrors.Refused(PhotoErrors.TooManyAlbums);
        var id = Guid.CreateVersion7();
        await c.Tx.ExecAsync("insert into albums (id, owner, title) values ($1, $2, $3)", c.Ct, id, c.UserId, title);
        IReadOnlyList<Guid> added = [];
        if (c.In.Photos is { Length: > 0 } photos)
        {
            var put = await AlbumWrites.AddAsync(c.Tx, c.UserId, id, [.. photos.Distinct()], c.Ct);
            if (!put.Ok) return put.Error!;
            added = put.Value;
        }
        var step = await UndoSteps.KeepAsync(c, "album_create", new JsonObject { ["album"] = id.ToString(), ["title"] = title, ["items"] = UndoSteps.List(added.Select(i => i.ToString())) },
            "album", id, null, new JsonObject { ["title"] = title, ["photos"] = added.Count });
        return new AlbumMade(step, id);
    }
}

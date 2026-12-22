using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Base.Web;
using Photos.Library;

namespace Photos.Albums;

/// <param name="Album">The album.</param><param name="Photos">The pictures.</param>
public sealed record AlbumPhotosInput(Guid Album, Guid[] Photos)
{
    internal Error? Problem()
    {
        var v = new Validator();
        Inputs.Photos(v, "photos", Photos, AlbumLimits.MaxPerCall);
        return v.Error;
    }
}

/// <summary>Puts pictures of the person into an album of theirs. A picture that is not theirs or in the bin, and an album that is not theirs, are 404; one that is in already stays.</summary>
[Tool(Main = true)]
public sealed class AddToAlbum : Service<AlbumPhotosInput, Changed>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Undo = typeof(UndoChange) };

    protected override Error? Validate(AlbumPhotosInput input) => input.Problem();

    protected override async ValueTask<Result<Changed>> Run(Call<AlbumPhotosInput> c)
    {
        if (await AlbumWrites.OwnAsync(c.Tx, c.UserId, c.In.Album, c.Ct) is null) return Error.NotFound();
        var added = await AlbumWrites.AddAsync(c.Tx, c.UserId, c.In.Album, [.. c.In.Photos.Distinct()], c.Ct);
        if (!added.Ok) return added.Error!;
        if (added.Value.Count == 0) return c.Recording ? PhotoErrors.Refused(PhotoErrors.Unchanged) : new Changed(Guid.Empty, 0);
        var step = await UndoSteps.KeepAsync(c, "album_add", new JsonObject { ["album"] = c.In.Album.ToString(), ["items"] = UndoSteps.List(added.Value.Select(i => i.ToString())) },
            "album", c.In.Album, null, new JsonObject { ["added"] = added.Value.Count });
        return new Changed(step, added.Value.Count);
    }
}

/// <summary>Takes pictures out of an album; they stay in the library. The owner takes out any, a member only what they added. A picture that is not in the album is 404.</summary>
[Tool]
public sealed class RemoveFromAlbum : Service<AlbumPhotosInput, Changed>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Undo = typeof(UndoChange) };

    protected override Error? Validate(AlbumPhotosInput input) => input.Problem();

    protected override async ValueTask<Result<Changed>> Run(Call<AlbumPhotosInput> c)
    {
        var photos = c.In.Photos.Distinct().ToArray();
        var rows = await c.Tx.QueryAsync("""
            delete from album_items ai using albums al, library_items li
            where al.id = $2 and ai.album = al.id and li.id = ai.item and li.asset = any($3)
              and (al.owner = $1 or (ai.added_by = $1 and exists (select 1 from album_members m where m.album = al.id and m.person = $1 and m.role = 'add')))
            returning li.asset, ai.item, ai.added_by, ai.added_at::text, ai.position
            """, static r => (Asset: r.GetGuid(0), Item: r.GetGuid(1), By: r.GetGuid(2), At: r.GetString(3), Place: r.GetInt32(4)), c.Ct, c.UserId, c.In.Album, photos);
        if (rows.Select(r => r.Asset).Distinct().Count() != photos.Length) return Error.NotFound();
        var kept = new JsonArray([.. rows.Select(r => (JsonNode)new JsonObject { ["item"] = r.Item.ToString(), ["by"] = r.By.ToString(), ["at"] = r.At, ["place"] = r.Place })]);
        var step = await UndoSteps.KeepAsync(c, "album_remove", new JsonObject { ["album"] = c.In.Album.ToString(), ["items"] = kept }, "album", c.In.Album, new JsonObject { ["photos"] = rows.Count }, null);
        return new Changed(step, rows.Count);
    }
}

/// <param name="Album">The album.</param><param name="Photo">A picture in it, shown on its card.</param>
public sealed record CoverInput(Guid Album, Guid Photo);

/// <summary>Chooses the picture on the card of an album of the person; only a picture that is in it.</summary>
[NoTool("a cover is chosen by eye")]
public sealed class SetAlbumCover : Service<CoverInput, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<None>> Run(Call<CoverInput> c) =>
        await c.Tx.ExecAsync("""
            update albums al set cover = t.item, changed = now() from
              (select ai.item from album_items ai join visible_assets($1) v on v.item_id = ai.item where ai.album = $2 and v.asset_id = $3 limit 1) t
            where al.id = $2 and al.owner = $1
            """, c.Ct, c.UserId, c.In.Album, c.In.Photo) == 1 ? new None() : Error.NotFound();
}

/// <param name="Album">The album.</param><param name="Sort"><c>day</c> or <c>hand</c>.</param><param name="Photos">By hand: the pictures in their new order; the others follow as they were.</param>
public sealed record OrderInput(Guid Album, string Sort, Guid[]? Photos = null);

/// <summary>Sets whether an album of the person is shown by day or by hand, and the order by hand.</summary>
[NoTool("the order is arranged by eye")]
public sealed class OrderAlbum : Service<OrderInput, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override Error? Validate(OrderInput input)
    {
        var v = new Validator();
        v.OneOf("sort", input.Sort, ["day", "hand"]);
        if (input.Photos is { Length: > AlbumLimits.MaxPerAlbum }) v.Fail("photos", Validator.TooLong);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<OrderInput> c)
    {
        if (await AlbumWrites.OwnAsync(c.Tx, c.UserId, c.In.Album, c.Ct) is null) return Error.NotFound();
        await c.Tx.ExecAsync("update albums set sort = $3, changed = now() where id = $2 and owner = $1", c.Ct, c.UserId, c.In.Album, c.In.Sort);
        if (c.In.Photos is { Length: > 0 } photos)
            await c.Tx.ExecAsync("""
                update album_items ai set position = n.place from (
                  select i.item, row_number() over (order by t.n nulls last, i.position)::int as place
                  from album_items i join library_items li on li.id = i.item left join unnest($2::uuid[]) with ordinality as t(asset, n) on t.asset = li.asset
                  where i.album = $1) n
                where ai.album = $1 and ai.item = n.item
                """, c.Ct, c.In.Album, photos.Distinct().ToArray());
        return new None();
    }
}

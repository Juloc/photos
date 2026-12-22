using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>Sets or clears the favourite mark of the caller's own live pictures; one that is not theirs or is in the bin is 404 and nothing changes.</summary>
[Tool]
public sealed class SetFavourite : Service<FavouriteInput, Changed>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Undo = typeof(UndoChange) };

    protected override Error? Validate(FavouriteInput input)
    {
        var v = new Validator();
        Inputs.Photos(v, "photos", input.Photos, Albums.AlbumLimits.MaxPerCall);
        return v.Error;
    }

    protected override async ValueTask<Result<Changed>> Run(Call<FavouriteInput> c)
    {
        var photos = c.In.Photos.Distinct().ToArray();
        var rows = await c.Tx.QueryAsync("select id, favourite from library_items where person = $1 and asset = any($2) and deleted_at is null for update",
            static r => (Item: r.GetGuid(0), On: r.GetBoolean(1)), c.Ct, c.UserId, photos);
        if (rows.Count != photos.Length) return Error.NotFound();
        var other = rows.Where(r => r.On != c.In.On).Select(r => r.Item).ToArray();
        if (other.Length == 0) return c.Recording ? PhotoErrors.Refused(PhotoErrors.Unchanged) : new Changed(Guid.Empty, 0);
        await c.Tx.ExecAsync("update library_items set favourite = $3 where person = $1 and id = any($2)", c.Ct, c.UserId, other, c.In.On);
        var step = await UndoSteps.KeepAsync(c, "favourite", new JsonObject { ["old"] = !c.In.On, ["items"] = UndoSteps.List(other.Select(i => i.ToString())) },
            "photo", photos[0], new JsonObject { ["favourite"] = !c.In.On, ["photos"] = other.Length }, new JsonObject { ["favourite"] = c.In.On });
        return new Changed(step, other.Length);
    }
}

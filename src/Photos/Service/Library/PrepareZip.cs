using Base.Core;
using Base.Service;
using Photos.Albums;

namespace Photos.Library;

/// <param name="Album">An album of the person's to take whole, or null.</param><param name="Photos">Else the chosen pictures.</param>
public sealed record ZipInput(Guid? Album = null, Guid[]? Photos = null);

/// <summary>What goes into a zip: its title (an album's name) and the pictures in their order.</summary>
public sealed record ZipPlan(string? Title, Guid[] Assets);

/// <summary>
/// The pictures of a zip download: those of an album the person sees, or of the chosen ones those they may see; at most <see cref="Max"/>. An album they do not see, and a choice with nothing of theirs in it, are 404. The download itself
/// asks the view again for each picture as it is written.
/// </summary>
[NoTool("a tool answers with words only, never with files")]
public sealed class PrepareZip : Service<ZipInput, ZipPlan>
{
    /// <summary>The most pictures of an album, and of a choice (a form takes about a thousand fields).</summary>
    public const int Max = AlbumLimits.MaxPerAlbum, MaxChosen = 1000;

    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    protected override async ValueTask<Result<ZipPlan>> Run(Call<ZipInput> c)
    {
        string? title = null;
        List<Guid> assets;
        if (c.In.Album is { } album)
        {
            var batch = c.Sql.Batch();
            var head = batch.Add($"select al.title from albums al where al.id = $2 and {AlbumWrites.Seen}", static r => r.GetString(0), c.UserId, album);
            var rows = batch.Add($"""
                select v.asset_id from albums al join album_items ai on ai.album = al.id join visible_assets($1) v on v.item_id = ai.item join library_items li on li.id = v.item_id
                where al.id = $2 and {AlbumWrites.Seen} order by case when al.sort = 'hand' then ai.position else 0 end, li.shown_at, li.id limit $3
                """, static r => r.GetGuid(0), c.UserId, album, Max + 1);
            await batch.RunAsync(c.Ct);
            if (head.Items.Count != 1) return Error.NotFound();
            title = head.Items[0];
            assets = [.. rows.Items.Distinct()];
        }
        else
        {
            var chosen = (c.In.Photos ?? []).Distinct().ToArray();
            if (chosen.Length > MaxChosen) return PhotoErrors.Refused(PhotoErrors.ZipTooMany);
            var visible = (await c.Sql.QueryAsync("select distinct asset_id from visible_assets($1) where asset_id = any($2)", static r => r.GetGuid(0), c.Ct, c.UserId, chosen)).ToHashSet();
            assets = [.. chosen.Where(visible.Contains)];
        }
        if (assets.Count > Max) return PhotoErrors.Refused(PhotoErrors.ZipTooMany);
        return assets.Count == 0 ? Error.NotFound() : new ZipPlan(title, [.. assets]);
    }
}

using Base.Core;
using Base.Service;
using Photos.Library;

namespace Photos.Albums;

/// <summary>One of the person's own albums as "add to album" offers it.</summary>
public sealed record AlbumChoice(Guid Id, string Title);

/// <summary>The albums of the person that do not hold one of their own pictures yet, in one trip; a picture that is not theirs or in the bin is 404.</summary>
[NoTool("the choice of the viewer's dialog")]
public sealed class ReadAlbumChoices : Service<Guid, IReadOnlyList<AlbumChoice>>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Write);

    protected override async ValueTask<Result<IReadOnlyList<AlbumChoice>>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var photo = batch.Add("select 1 from visible_assets($1) v join library_items li on li.id = v.item_id and li.person = $1 where v.asset_id = $2", static r => true, c.UserId, c.In);
        var albums = batch.Add("""
            select al.id, al.title from albums al
            where al.owner = $1 and not exists (select 1 from album_items ai join library_items li on li.id = ai.item where ai.album = al.id and li.person = $1 and li.asset = $2)
            order by lower(al.title), al.id limit 500
            """, static r => new AlbumChoice(r.GetGuid(0), r.GetString(1)), c.UserId, c.In);
        await batch.RunAsync(c.Ct);
        return photo.Items.Count == 1 ? albums.Items.ToList() : Error.NotFound();
    }
}

using Base.Core;
using Base.Service;

namespace Photos.Library;

/// <summary>What a file door asks first: may the caller see this asset (<c>visible_assets</c>), and where are its bytes. A photo of another person, one in the bin and one that is not there are the same 404.</summary>
[NoTool("the file doors call it")]
public sealed class OpenPhoto : Service<Guid, OpenedPhoto>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    protected override async ValueTask<Result<OpenedPhoto>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var photo = batch.Add("""
            select a.id, a.path, a.media_type, a.sha256, li.file_name, li.edit::text, a.derived_at is not null
            from visible_assets($1) v join library_items li on li.id = v.item_id and li.person = $1 join assets a on a.id = v.asset_id where v.asset_id = $2
            """, static r => new OpenedPhoto(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetFieldValue<byte[]>(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetBoolean(6)), c.UserId, c.In);
        // only the person's own sources: a file of somebody else's folder is never read for them, whatever it holds by now
        var places = batch.Add("""
            select s.folder, f.path, f.bytes, f.modified from asset_files f join sources s on s.id = f.source join assets a on a.id = f.asset
            where f.asset = $2 and s.person = $1 and a.path is null and f.missing_since is null order by s.created, f.path limit 5
            """, static r => new SourcePlace(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3)), c.UserId, c.In);
        await batch.RunAsync(c.Ct);
        return photo.Items.Count == 1 ? photo.Items[0] with { Places = [.. places.Items] } : Error.NotFound();
    }
}

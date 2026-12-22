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
        var rows = await c.Sql.QueryAsync("""
            select a.id, a.path, a.media_type, a.sha256, li.file_name, li.edit::text, a.derived_at is not null
            from visible_assets($1) v join library_items li on li.id = v.item_id and li.person = $1 join assets a on a.id = v.asset_id where v.asset_id = $2
            """, static r => new OpenedPhoto(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetFieldValue<byte[]>(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetBoolean(6)), c.Ct, c.UserId, c.In);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

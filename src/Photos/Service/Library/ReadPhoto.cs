using Base.Core;
using Base.Service;

namespace Photos.Library;

/// <summary>The facts of one picture in words. A place is only said to be known, never where it is.</summary>
public sealed record PhotoFacts(Guid Id, DateTime Day, string DayFrom, bool PlaceKnown, string? Camera, string? Lens, int? Width, int? Height, long Bytes, string MediaType, string FileName,
    bool Favourite, string Caption, string[] Tags, string[] Albums, string? Folder);

/// <summary>The facts of one of the caller's own live pictures; anything else is 404.</summary>
[Tool]
public sealed class ReadPhoto : Service<Guid, PhotoFacts>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    private const string Sql = $"""
        select v.asset_id, li.shown_at, {SearchPhotos.DayFrom}, (a.lat is not null and a.lon is not null) or (li.lat is not null and li.lon is not null), a.camera, a.lens, a.width, a.height, a.bytes, a.media_type, li.file_name,
               li.favourite, li.caption, li.tags, {SearchPhotos.AlbumsOf},
               (select s.folder from asset_files f join sources s on s.id = f.source where f.asset = a.id and s.person = $1 order by f.missing_since nulls first, s.created limit 1)
        from visible_assets($1) v join library_items li on li.id = v.item_id and li.person = $1 join assets a on a.id = v.asset_id where v.asset_id = $2
        """;

    protected override async ValueTask<Result<PhotoFacts>> Run(Call<Guid> c)
    {
        var rows = await c.Sql.QueryAsync(Sql, static r => new PhotoFacts(r.GetGuid(0), r.GetDateTime(1), r.GetString(2), r.GetBoolean(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5),
            r.IsDBNull(6) ? null : r.GetInt32(6), r.IsDBNull(7) ? null : r.GetInt32(7), r.GetInt64(8), r.GetString(9), r.GetString(10), r.GetBoolean(11), r.GetString(12), r.GetFieldValue<string[]>(13),
            r.GetFieldValue<string[]>(14), r.IsDBNull(15) ? null : r.GetString(15)), c.Ct, c.UserId, c.In);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

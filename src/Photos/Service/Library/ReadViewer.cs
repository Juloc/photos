using Base.Core;
using Base.Service;

namespace Photos.Library;

/// <summary>
/// Everything the viewer page shows of one photo, in one batch: the facts, the neighbours by the order of the timeline (up to <see cref="Around"/> each way, for the links and the strip) and the place in its day. A photo the caller does
/// not see (not theirs, or in the bin) is 404, the same answer as for one that is not there.
/// </summary>
[NoTool("the viewer of a person's own photo")]
public sealed class ReadViewer : Service<Guid, ViewerData>
{
    public const int Around = 5;
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    private const string One = """
        select li.id, li.shown_at, coalesce(a.taken_local, li.import_taken) is not null, li.favourite, a.derived_at is not null, li.file_name, a.media_type, a.bytes, a.width, a.height, coalesce(a.lat, li.lat), case when a.lat is null then li.lon else a.lon end, a.camera, a.lens,
               (select count(*) from visible_assets($1) v2 join library_items l2 on l2.id = v2.item_id and l2.person = $1 where l2.shown_at::date = li.shown_at::date) as in_day,
               (select count(*) from visible_assets($1) v2 join library_items l2 on l2.id = v2.item_id and l2.person = $1 where l2.shown_at::date = li.shown_at::date and (l2.shown_at, l2.id) >= (li.shown_at, li.id)) as pos,
               (select s.folder from asset_files f join sources s on s.id = f.source where f.asset = a.id and s.person = $1 order by f.missing_since nulls first, s.created limit 1) as folder,
               a.path is not null or a.inbox_since is not null or exists (select 1 from asset_files f join sources s on s.id = f.source where f.asset = a.id and s.person = $1 and f.missing_since is null) as has_original,
               li.day_from_file, li.caption, li.tags
        from visible_assets($1) v join library_items li on li.id = v.item_id and li.person = $1 join assets a on a.id = v.asset_id where v.asset_id = $2
        """;

    // the neighbours: $3 and $4 are the shown_at and id of the photo itself
    private const string Newer = """
        select v.asset_id, a.derived_at is not null from visible_assets($1) v join library_items li on li.id = v.item_id and li.person = $1 join assets a on a.id = v.asset_id
        where (li.shown_at, li.id) > ($2, $3) order by li.shown_at, li.id limit 5
        """;

    private const string Older = """
        select v.asset_id, a.derived_at is not null from visible_assets($1) v join library_items li on li.id = v.item_id and li.person = $1 join assets a on a.id = v.asset_id
        where (li.shown_at, li.id) < ($2, $3) order by li.shown_at desc, li.id desc limit 5
        """;

    // $2 is the person's own library row
    private const string InAlbums = $"""
        select al.id, al.title, al.owner = $1, al.cover is not distinct from $2 from album_items ai join albums al on al.id = ai.album
        where ai.item = $2 and {Albums.AlbumWrites.Seen} order by lower(al.title), al.id limit 50
        """;

    protected override async ValueTask<Result<ViewerData>> Run(Call<Guid> c)
    {
        var rows = await c.Sql.QueryAsync(One, static r => (Item: r.GetGuid(0), Shown: r.GetDateTime(1), Dated: r.GetBoolean(2), Fav: r.GetBoolean(3), Derived: r.GetBoolean(4), Name: r.GetString(5), Type: r.GetString(6), Bytes: r.GetInt64(7),
            W: r.IsDBNull(8) ? (int?)null : r.GetInt32(8), H: r.IsDBNull(9) ? (int?)null : r.GetInt32(9), Lat: r.IsDBNull(10) ? (double?)null : r.GetDouble(10), Lon: r.IsDBNull(11) ? (double?)null : r.GetDouble(11),
            Camera: r.IsDBNull(12) ? null : r.GetString(12), Lens: r.IsDBNull(13) ? null : r.GetString(13), InDay: (int)r.GetInt64(14), Pos: (int)r.GetInt64(15),
            Folder: r.IsDBNull(16) ? null : r.GetString(16), Original: r.GetBoolean(17), FromFile: r.GetBoolean(18), Caption: r.GetString(19), Tags: r.GetFieldValue<string[]>(20)), c.Ct, c.UserId, c.In);
        if (rows.Count == 0) return Error.NotFound();
        var p = rows[0];
        var batch = c.Sql.Batch();
        var newer = batch.Add(Newer, static r => new Neighbour(r.GetGuid(0), r.GetBoolean(1)), c.UserId, p.Shown, p.Item);
        var older = batch.Add(Older, static r => new Neighbour(r.GetGuid(0), r.GetBoolean(1)), c.UserId, p.Shown, p.Item);
        var albums = batch.Add(InAlbums, static r => new ViewerAlbum(r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3)), c.UserId, p.Item);
        await batch.RunAsync(c.Ct);
        // the newest of the "newer" ones is last in the strip's left side: they were read nearest first, the strip shows the farthest first
        var left = newer.Items.AsEnumerable().Reverse().ToList();
        return new ViewerData(c.In, p.Shown, p.Dated, p.Fav, p.Derived, p.Name, p.Type, p.Bytes, p.W, p.H, p.Lat, p.Lon, p.Camera, p.Lens, p.Pos, p.InDay, left, [.. older.Items], p.Folder, p.Original) { DayFromFile = p.FromFile, Caption = p.Caption, Tags = p.Tags, Albums = [.. albums.Items] };
    }
}

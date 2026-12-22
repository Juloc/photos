using Npgsql;
using Photos.Library;

namespace Photos.Library;

/// <summary>
/// Where the bytes of a picture the person may see are: the one question of the file doors and of the zip download. <c>visible_assets</c> decides; when the asset is visible twice (the person's own and one of an album) their own row is taken.
/// $1 is the person, $2 the asset.
/// </summary>
public static class PhotoAccess
{
    private const string Chosen = "(select li.id from visible_assets($1) v join library_items li on li.id = v.item_id where v.asset_id = $2 order by (li.person = $1) desc limit 1)";

    public const string Sql = $"""
        select a.id, a.path, a.media_type, a.sha256, li.file_name, li.edit::text, a.derived_at is not null, li.shown_at, a.inbox_since is not null, (select marker from originals_tree where id = 1), a.kept_since is not null
        from library_items li join assets a on a.id = li.asset where li.id = {Chosen}
        """;

    // only the sources of the person whose row it is: a file of somebody else's folder is never read, whatever it holds by now
    public const string PlacesSql = $"""
        select s.folder, f.path, f.bytes, f.modified from asset_files f join sources s on s.id = f.source join assets a on a.id = f.asset
        where f.asset = $2 and a.path is null and a.inbox_since is null and f.missing_since is null and s.person = (select person from library_items where id = {Chosen})
        order by s.created, f.path limit 5
        """;

    public static OpenedPhoto Row(NpgsqlDataReader r) => new(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetFieldValue<byte[]>(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetBoolean(6))
    {
        ShownAt = r.GetDateTime(7),
        InInbox = r.GetBoolean(8),
        TreeMarker = r.IsDBNull(9) ? null : r.GetString(9),
        Kept = r.GetBoolean(10),
    };

    public static SourcePlace Place(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3));
}

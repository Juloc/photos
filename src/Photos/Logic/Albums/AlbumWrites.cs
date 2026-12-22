using Base.Core;
using Base.Data;
using Base.Web;
using Photos.Library;

namespace Photos.Albums;

/// <summary>What more than one service of the albums asks or does. Every statement names the person (DATA-03); the album is <c>al</c> in the SQL below.</summary>
public static class AlbumWrites
{
    /// <summary>SQL: the person $1 sees the album <c>al</c> (their own, or one they are a member of).</summary>
    public const string Seen = "(al.owner = $1 or exists (select 1 from album_members m where m.album = al.id and m.person = $1))";

    /// <summary>Locks the person's own album (only its owner changes it); null when it is not theirs.</summary>
    public static async ValueTask<(string Title, string Sort, Guid? Cover)?> OwnAsync(SqlTx tx, Guid person, Guid album, CancellationToken ct)
    {
        var rows = await tx.QueryAsync("select title, sort, cover from albums where id = $2 and owner = $1 for update",
            static r => (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2)), ct, person, album);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>
    /// Adds pictures of the person's own library to an album of theirs that the caller has locked (<see cref="OwnAsync"/>), at its end in the order of the days. A picture that is not theirs, or in the bin, is "not found" and nothing is added.
    /// Returns the library rows that were new.
    /// </summary>
    public static async ValueTask<Result<IReadOnlyList<Guid>>> AddAsync(SqlTx tx, Guid person, Guid album, Guid[] photos, CancellationToken ct)
    {
        var items = await tx.QueryAsync("""
            select li.id from visible_assets($1) v join library_items li on li.id = v.item_id and li.person = $1
            where v.asset_id = any($2) order by li.shown_at, li.id
            """, static r => r.GetGuid(0), ct, person, photos);
        if (items.Count != photos.Length) return Error.NotFound();
        var added = await tx.QueryAsync("""
            insert into album_items (album, item, added_by, position)
            select $1, t.item, $2, coalesce((select max(position) from album_items where album = $1), 0) + t.n
            from unnest($3::uuid[]) with ordinality as t(item, n)
            on conflict (album, item) do nothing
            returning item
            """, static r => r.GetGuid(0), ct, album, person, items.ToArray());
        var total = await tx.QueryAsync("select count(*) from album_items where album = $1", static r => r.GetInt64(0), ct, album);
        if (total[0] > AlbumLimits.MaxPerAlbum) return PhotoErrors.Refused(PhotoErrors.AlbumFull);
        if (added.Count > 0) await tx.ExecAsync("update albums set changed = now() where id = $1", ct, album);
        return added.ToArray();
    }
}

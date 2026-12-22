using Base.Core;
using Base.Service;
using Photos.Library;

namespace Photos.Albums;

/// <summary>The albums the person sees (their own and those they are a member of), the one with the newest picture first, with cover, count and span of days, in one trip.</summary>
[Tool(Main = true)]
public sealed class ListAlbums : Service<None, IReadOnlyList<AlbumRow>>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    /// <summary>The list's columns, joined to the album <c>al</c> of the person $1; the pictures counted and shown are those <c>visible_assets</c> lets the person see.</summary>
    internal const string Columns = """
        select al.id, al.title, al.owner = $1, al.sort, count(li.id)::int, min(li.shown_at)::date, max(li.shown_at)::date, cov.asset, coalesce(cov.derived, false)
        from albums al
        left join album_items ai on ai.album = al.id
        left join (visible_assets($1) v join library_items li on li.id = v.item_id) on li.id = ai.item
        left join lateral (
          select l2.asset, a2.derived_at is not null as derived
          from album_items i2 join visible_assets($1) v2 on v2.item_id = i2.item join library_items l2 on l2.id = v2.item_id join assets a2 on a2.id = l2.asset
          where i2.album = al.id order by (i2.item = al.cover) desc nulls last, l2.shown_at, l2.id limit 1) cov on true
        """;

    internal static AlbumRow Read(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.GetString(3), r.GetInt32(4),
        r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6), r.IsDBNull(7) ? null : r.GetGuid(7), r.GetBoolean(8));

    protected override async ValueTask<Result<IReadOnlyList<AlbumRow>>> Run(Call<None> c) =>
        await c.Sql.QueryAsync(Columns + " where " + AlbumWrites.Seen + " group by al.id, cov.asset, cov.derived order by max(li.shown_at) desc nulls last, al.created desc limit " + AlbumLimits.MaxAlbums,
            Read, c.Ct, c.UserId);
}

using Base.Core;
using Base.Service;
using Photos.Library;

namespace Photos.Albums;

/// <summary>The albums the person sees (their own and those they are a member of), the one with the newest picture first, with cover, count and span of days, in one trip.</summary>
[Tool(Main = true)]
public sealed class ListAlbums : Service<None, IReadOnlyList<AlbumRow>>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    /// <summary>
    /// The query of the headers of the albums <c>al</c> that <paramref name="where"/> picks (it names the person, $1). The pictures counted and shown are those <c>visible_assets</c> lets the person see; they are gathered once for all
    /// the albums, never once per album.
    /// </summary>
    internal static string Headers(string where) => $"""
        with al as (select al.id, al.title, al.owner, al.sort, al.cover, al.created from albums al where {where}),
        seen as materialized (
          select ai.album, li.id as item, li.asset, li.shown_at from al
          join album_items ai on ai.album = al.id
          join library_items li on li.id = ai.item
          where li.id in (select item_id from visible_assets($1))),
        span as (select album, count(*)::int as photos, min(shown_at)::date as first, max(shown_at)::date as last, max(shown_at) as newest from seen group by album),
        cov as (select distinct on (s.album) s.album, s.asset from seen s join al on al.id = s.album order by s.album, (s.item = al.cover) desc nulls last, s.shown_at, s.item)
        select al.id, al.title, al.owner = $1, al.sort, coalesce(span.photos, 0), span.first, span.last, cov.asset, a.derived_at is not null
        from al left join span on span.album = al.id left join cov on cov.album = al.id left join assets a on a.id = cov.asset
        order by span.newest desc nulls last, al.created desc limit {AlbumLimits.MaxAlbums}
        """;

    private static readonly string All = Headers(AlbumWrites.Seen);

    internal static AlbumRow Read(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.GetString(3), r.GetInt32(4),
        r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6), r.IsDBNull(7) ? null : r.GetGuid(7), !r.IsDBNull(7) && r.GetBoolean(8));

    protected override async ValueTask<Result<IReadOnlyList<AlbumRow>>> Run(Call<None> c) =>
        await c.Sql.QueryAsync(All, Read, c.Ct, c.UserId);
}

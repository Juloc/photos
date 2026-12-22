using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Web;
using Photos.Library;

namespace Photos.Albums;

/// <param name="Album">The album.</param><param name="After">The cursor of the previous page (its <c>Next</c>); null is the start.</param>
public sealed record AlbumQuery(Guid Album, string? After = null, int Limit = ReadTimeline.PageSize);

/// <summary>One page of an album in its order, with the header of the album, in one trip. An album the person does not see is 404; a picture in the bin or hidden is not in it.</summary>
[Tool(Main = true)]
public sealed class ReadAlbum : Service<AlbumQuery, AlbumPageData>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    // $2 the album, $3..$5 the cursor (the place by hand or 0, the day, the row), $6 the first page
    private const string Rows = """
        select li.id, v.asset_id, li.shown_at, li.favourite and li.person = $1, a.derived_at is not null, a.kind, case when al.sort = 'hand' then ai.position else 0 end
        from albums al
        join album_items ai on ai.album = al.id
        join visible_assets($1) v on v.item_id = ai.item
        join library_items li on li.id = v.item_id
        join assets a on a.id = v.asset_id
        where al.id = $2 and (al.owner = $1 or exists (select 1 from album_members m where m.album = al.id and m.person = $1))
          and ($6::boolean or (case when al.sort = 'hand' then ai.position else 0 end, li.shown_at, li.id) > ($3, $4, $5))
        order by 7, 3, 1 limit $7
        """;

    private static readonly string Header = ListAlbums.Headers("al.id = $2 and " + AlbumWrites.Seen);

    protected override async ValueTask<Result<AlbumPageData>> Run(Call<AlbumQuery> c)
    {
        var limit = Math.Clamp(c.In.Limit, 1, ReadTimeline.PageSize);
        var first = !TryAfter(c.In.After, out var place, out var shown, out var id);
        var batch = c.Sql.Batch();
        var head = batch.Add(Header, ListAlbums.Read, c.UserId, c.In.Album);
        var rows = batch.Add(Rows, static r => (Item: r.GetGuid(0), Row: new TimelineRow(r.GetGuid(1), r.GetDateTime(2), r.GetBoolean(3), r.GetBoolean(4), r.GetString(5)), Place: r.GetInt32(6)),
            c.UserId, c.In.Album, place, shown, id, first, limit + 1);
        await batch.RunAsync(c.Ct);
        if (head.Items.Count != 1) return Error.NotFound();
        var page = Page<(Guid Item, TimelineRow Row, int Place)>.From(rows.Items, limit, x => Cursor.Encode(x.Place.ToString(CultureInfo.InvariantCulture), x.Row.ShownAt.ToString("o", CultureInfo.InvariantCulture), x.Item.ToString("N")));
        return new AlbumPageData(head.Items[0], [.. page.Items.Select(x => x.Row)], page.Next);
    }

    private static bool TryAfter(string? after, out int place, out DateTime shown, out Guid id)
    {
        (place, shown, id) = (0, DateTime.MinValue, Guid.Empty);
        if (!Cursor.TryDecode(after, 3, out var parts) || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out place) || !Guid.TryParseExact(parts[2], "N", out id)) return false;
        return DateTime.TryParseExact(parts[1], "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out shown);
    }
}

using Base.Core;
using Base.Service;
using Npgsql;

namespace Photos.Library;

/// <param name="After">The cursor of the previous page (its <c>Next</c>); null or a text that is no cursor is the start.</param>
/// <param name="Favourites">Only the favourites.</param>
public sealed record TimelineQuery(string? After = null, int Limit = ReadTimeline.PageSize, bool Favourites = false);

/// <summary>
/// One bounded page of the caller's photos, newest first by the day taken, by the cursor (shown_at, id) of LIST-01: about 200 photos a page, never a count. It reads through <c>visible_assets</c> (SEC-03) and joins the
/// library row of the person for the favourite mark and the time.
/// </summary>
[NoTool("a person's own timeline; an AI reads it later through search")]
public sealed class ReadTimeline : Service<TimelineQuery, TimelineList>
{
    public const int PageSize = 200;
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    private const string Sql = """
        select li.id, v.asset_id, li.shown_at, li.favourite, a.derived_at is not null, a.kind
        from visible_assets($1) v
        join library_items li on li.id = v.item_id and li.person = $1
        join assets a on a.id = v.asset_id
        where ($5::boolean or (li.shown_at, li.id) < ($2, $3)) and (not $6::boolean or li.favourite)
        order by li.shown_at desc, li.id desc limit $4
        """;

    protected override async ValueTask<Result<TimelineList>> Run(Call<TimelineQuery> c)
    {
        var limit = Math.Clamp(c.In.Limit, 1, PageSize);
        var first = !TryAfter(c.In.After, out var shown, out var id);
        var rows = await c.Sql.QueryAsync(Sql, static r => (Item: r.GetGuid(0), Row: new TimelineRow(r.GetGuid(1), r.GetDateTime(2), r.GetBoolean(3), r.GetBoolean(4), r.GetString(5))), c.Ct,
            c.UserId, shown, id, limit + 1, first, c.In.Favourites);
        var page = Page<(Guid Item, TimelineRow Row)>.From(rows, limit, x => Cursor.Encode(x.Row.ShownAt.ToString("o", System.Globalization.CultureInfo.InvariantCulture), x.Item.ToString("N")));
        return new TimelineList([.. page.Items.Select(x => x.Row)], page.Next);
    }

    private static bool TryAfter(string? after, out DateTime shown, out Guid id)
    {
        (shown, id) = (DateTime.MinValue, Guid.Empty);
        if (!Cursor.TryDecode(after, 2, out var parts) || !Guid.TryParseExact(parts[1], "N", out id)) return false;
        return DateTime.TryParseExact(parts[0], "o", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out shown);
    }
}

using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <param name="Words">Words that must each be in the file name, the caption, a tag, the name of an album or the camera; none is everything.</param>
/// <param name="From">The first day.</param><param name="To">The last day.</param><param name="After">The cursor of the previous page (its <c>Next</c>).</param>
public sealed record SearchQuery(string? Words = null, DateOnly? From = null, DateOnly? To = null, string? After = null, int Limit = 50);

/// <summary>One hit, in words only: its id, day and where the day is from (<c>taken</c>, <c>file</c> or <c>added</c>), favourite, file name, caption, tags and albums.</summary>
public sealed record PhotoHit(Guid Id, DateTime Day, string DayFrom, bool Favourite, string FileName, string Caption, string[] Tags, string[] Albums);

/// <summary>A page of hits, newest first.</summary>
public sealed record SearchHits(IReadOnlyList<PhotoHit> Photos, string? Next);

/// <summary>Searches the person's own pictures (those <c>visible_assets</c> lets them see and that are theirs) by words and days.</summary>
[Tool(Main = true)]
public sealed class SearchPhotos : Service<SearchQuery, SearchHits>
{
    public const int MaxWords = 8, MaxLimit = 100;

    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    internal const string DayFrom = "case when a.taken_local is not null or li.import_taken is not null then 'taken' when li.day_from_file then 'file' else 'added' end";

    /// <summary>The names of the albums the person $1 sees that hold the row <c>li</c>.</summary>
    internal const string AlbumsOf = "array(select al.title from album_items ai join albums al on al.id = ai.album where ai.item = li.id and (al.owner = $1 or exists (select 1 from album_members m where m.album = al.id and m.person = $1)) order by lower(al.title))";

    private const string Sql = $"""
        select li.id, v.asset_id, li.shown_at, {DayFrom}, li.favourite, li.file_name, li.caption, li.tags, {AlbumsOf}
        from visible_assets($1) v join library_items li on li.id = v.item_id and li.person = $1 join assets a on a.id = v.asset_id
        where not exists (select 1 from unnest($2::text[]) w where not (li.file_name ilike w or li.caption ilike w or coalesce(a.camera, '') ilike w
                  or exists (select 1 from unnest(li.tags) t where t ilike w) or exists (select 1 from unnest({AlbumsOf}) n where n ilike w)))
          and li.shown_at >= $3 and li.shown_at < $4
          and ($7::boolean or (li.shown_at, li.id) < ($5, $6))
        order by li.shown_at desc, li.id desc limit $8
        """;

    protected override Error? Validate(SearchQuery input)
    {
        var v = new Validator();
        v.OptionalText("words", input.Words, 200);
        return v.Error;
    }

    protected override async ValueTask<Result<SearchHits>> Run(Call<SearchQuery> c)
    {
        var limit = Math.Clamp(c.In.Limit, 1, MaxLimit);
        var words = (c.In.Words ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(MaxWords)
            .Select(w => "%" + w.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%").ToArray();
        var from = c.In.From is { } f ? f.ToDateTime(TimeOnly.MinValue) : new DateTime(1, 1, 1);
        var to = c.In.To is { } t && t < DateOnly.MaxValue ? t.AddDays(1).ToDateTime(TimeOnly.MinValue) : new DateTime(9999, 12, 31);
        var first = !TryAfter(c.In.After, out var shown, out var id);
        var rows = await c.Sql.QueryAsync(Sql, static r => (Item: r.GetGuid(0), Hit: new PhotoHit(r.GetGuid(1), r.GetDateTime(2), r.GetString(3), r.GetBoolean(4), r.GetString(5), r.GetString(6), r.GetFieldValue<string[]>(7), r.GetFieldValue<string[]>(8))),
            c.Ct, c.UserId, words, from, to, shown, id, first, limit + 1);
        var page = Page<(Guid Item, PhotoHit Hit)>.From(rows, limit, x => Cursor.Encode(x.Hit.Day.ToString("o", CultureInfo.InvariantCulture), x.Item.ToString("N")));
        return new SearchHits([.. page.Items.Select(x => x.Hit)], page.Next);
    }

    private static bool TryAfter(string? after, out DateTime shown, out Guid id)
    {
        (shown, id) = (DateTime.MinValue, Guid.Empty);
        if (!Cursor.TryDecode(after, 2, out var parts) || !Guid.TryParseExact(parts[1], "N", out id)) return false;
        return DateTime.TryParseExact(parts[0], "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out shown);
    }
}

using System.Globalization;
using Base.Ui;

namespace Photos.Library;

/// <summary>
/// The grid of the timeline and the bin (a part of this app's own subject, CODE-07): the photos by day, newest first, a heading for every month and for every day. A tile is a link to the viewer; its picture is the tile of the door, or a calm
/// placeholder while the derived files are not made yet (the door would answer 404; the page does not ask for what is not there). Written straight into the buffer: no object per photo.
/// </summary>
public sealed class PhotoGrid(IReadOnlyList<TimelineRow> rows) : IComponent
{
    /// <summary>Headings for every month and day; false for pictures in an order of their own (an album sorted by hand).</summary>
    public bool Headings { get; init; } = true;

    private static readonly Attr Loading = Attr.Of("loading"), Decoding = Attr.Of("decoding");

    public void Write(ref Html h)
    {
        h.Use("p/PhotoGrid.css");
        h.Open(Tag.Div); h.Class("ph"u8);
        DateOnly? day = null;
        (int Year, int Month)? month = null;
        var open = false;
        foreach (var row in rows)
        {
            var d = Headings ? DateOnly.FromDateTime(row.ShownAt) : DateOnly.MinValue;
            if (day != d)
            {
                if (open) { h.Close(Tag.Div); h.Close(Tag.Section); }
                if (Headings && month != (d.Year, d.Month))
                {
                    month = (d.Year, d.Month);
                    h.Open(Tag.H2); h.Class("ph-month"u8); h.T("month." + d.Month.ToString(CultureInfo.InvariantCulture), ("year", d.Year.ToString(CultureInfo.InvariantCulture))); h.Close(Tag.H2);
                }
                day = d;
                h.Open(Tag.Section); h.Class("ph-day"u8);
                if (Headings) { h.Open(Tag.H3); h.Class("ph-day-head"u8); h.ShortDate(d); h.Close(Tag.H3); }
                h.Open(Tag.Div); h.Class("ph-grid"u8);
                open = true;
            }
            Tile(ref h, row.Asset, row.Favourite, row.Derived, "/p/");
        }
        if (open) { h.Close(Tag.Div); h.Close(Tag.Section); }
        h.Close(Tag.Div);
    }

    /// <summary>One square tile: a link to the viewer with the picture, the favourite mark and, while there is no picture yet, the placeholder.</summary>
    public static void Tile(ref Html h, Guid asset, bool favourite, bool derived, string href)
    {
        h.Open(Tag.A); h.Class("ph-tile"u8); if (!derived) h.Class("ph-wait"u8); h.SetUrl(Attr.Href, href, asset); h.AttrT(Attr.AriaLabel, "photos.open");
        if (derived) { h.Open(Tag.Img); h.SetUrl(Attr.Src, "/p/", asset, "/tile"); h.Set(Attr.Alt, ""); h.Set(Loading, "lazy"); h.Set(Decoding, "async"); h.Close(Tag.Img); }
        else Icon.Write(ref h, Ic.Image);
        if (favourite) { h.Open(Tag.Span); h.Class("ph-fav"u8); Icon.Write(ref h, "heart"); h.Close(Tag.Span); }
        h.Close(Tag.A);
    }
}

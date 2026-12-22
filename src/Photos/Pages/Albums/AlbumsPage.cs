using System.Globalization;
using Base.Service;
using Base.Ui;
using Photos.Library;

namespace Photos.Albums;

/// <summary>Alben: every album the person sees as a card with its cover, how many pictures it holds and the years they span.</summary>
[Page("/albums", PhotoPermissions.Read)]
// every album on one page, a card each (at most 500, about 600 bytes a card): no pager until somebody has that many
[Budget(Kb = 350)]
public sealed class AlbumsPage(ListAlbums list) : Page
{
    private IReadOnlyList<AlbumRow> _albums = [];
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(PhotoPermissions.Write);
        var result = await c.Run(list, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _albums = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.albums");
        if (_canWrite) page.Action(new LinkButton("/albums/new", "albums.new", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true });
        if (_albums.Count == 0)
        {
            page.Add(new EmptyState(Ic.Grid, "albums.empty", _canWrite ? "albums.empty_text" : "albums.empty_read_only", _canWrite ? "/albums/new" : null, "albums.new") { Dialog = true });
            return;
        }
        page.Add(new Cards(_albums));
    }

    private sealed class Cards(IReadOnlyList<AlbumRow> albums) : IComponent
    {
        public void Write(ref Html h)
        {
            var cards = new MediaCard[albums.Count];
            for (var i = 0; i < cards.Length; i++)
            {
                var a = albums[i];
                // the notebook shape (3:4) is the closest base has to a landscape or square picture
                cards[i] = new MediaCard(a.Title, "/albums/" + a.Id)
                {
                    Shape = MediaShape.Notebook, KindIcon = Ic.Image,
                    Image = a.Cover is { } cover && a.CoverDerived ? "/p/" + cover + "/tile" : null,
                    Kind = a.Photos == 1 ? h.Plain("albums.one") : h.Plain("albums.count").Replace("{n}", a.Photos.ToString(CultureInfo.InvariantCulture)),
                    Year = a.From is { } from && a.To is { } to ? from.Year == to.Year ? from.Year.ToString(CultureInfo.InvariantCulture) : from.Year.ToString(CultureInfo.InvariantCulture) + " – " + to.Year.ToString(CultureInfo.InvariantCulture) : null,
                };
            }
            new MediaRow(cards) { Wrap = true }.Write(ref h);
        }
    }
}

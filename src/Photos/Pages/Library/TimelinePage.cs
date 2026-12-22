using Base.Core;
using Base.Service;
using Base.Ui;

namespace Photos.Library;

/// <summary>
/// Fotos, the start page: the photos by day, newest first, a heading for every month, in pages of about 200 photos by cursor (a link "Older photos" at the end: it works without script, LIST-01). The photos come through
/// <c>visible_assets</c>; a tile whose derived files are not made yet shows a calm placeholder. The main action is the upload; under <c>/favourites</c> only the favourites.
/// </summary>
[Page("/", PhotoPermissions.Read)]
public class TimelinePage(ReadTimeline read) : Page
{
    private TimelineList _list = new([], null);
    private bool _fav;
    private bool _canWrite;

    /// <summary>Only the favourites (<see cref="FavouritesPage"/>).</summary>
    protected virtual bool Favourites => false;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(PhotoPermissions.Write);
        _fav = Favourites;
        var result = await c.Run(read, new TimelineQuery(c.Query("after"), ReadTimeline.PageSize, _fav));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title(_fav ? "photos.favourites" : "nav.photos");
        // the top bar of this app (decision 3): the title, the one main action (the upload), the person; a phone gets the upload in the bar's slot, a computer in the head
        if (_canWrite)
        {
            page.TopBarSlot(new LinkButton("/upload", "photos.upload", ButtonKind.Quiet) { IconName = "upload", IconOnly = true });
            page.Action(new LinkButton("/upload", "photos.upload", ButtonKind.Primary) { IconName = "upload" });
        }
        page.Add(new Chips("photos.show", new Chip("/", "photos.all", On: !_fav), new Chip("/favourites", "photos.favourites", On: _fav)));
        if (_list.Rows.Count == 0)
        {
            page.Add(_fav ? new EmptyState("heart", "photos.no_favourites", "photos.no_favourites_text")
                : new EmptyState(Ic.Image, "photos.empty", _canWrite ? "photos.empty_text" : "photos.empty_read_only", _canWrite ? "/upload" : null, "photos.upload", "upload"));
            return;
        }
        page.Add(new PhotoGrid(_list.Rows));
        if (_list.Next is { } next) page.Add(new Pager((_fav ? "/favourites?after=" : "/?after=") + next));
    }
}

/// <summary>Favoriten: the same timeline with only the favourites, a place of its own in the menu.</summary>
[Page("/favourites", PhotoPermissions.Read)]
public sealed class FavouritesPage(ReadTimeline read) : TimelinePage(read)
{
    protected override bool Favourites => true;
}

using System.Globalization;
using Base.Service;
using Base.Ui;
using Photos.Library;

namespace Photos.Albums;

/// <summary>One album: its pictures in its order (today's grid of the app), download as zip, and for its owner rename and delete. An album the person does not see is 404.</summary>
[Page("/albums/{id:guid}", PhotoPermissions.Read)]
public sealed class AlbumPage(ReadAlbum read) : Page
{
    private AlbumPageData _data = null!;
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(PhotoPermissions.Write);
        var result = await c.Run(read, new AlbumQuery(c.RouteGuid("id") ?? Guid.Empty, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    public override void Define(PageBody page)
    {
        var album = _data.Album;
        var id = album.Id;
        page.TitleOf(album.Title).Back("/albums");
        if (album.Photos > 0) page.Action(new LinkButton($"/albums/{id}/zip", "albums.download", ButtonKind.Outline) { IconName = "download" });
        if (_canWrite && album.Mine)
        {
            page.Action(new LinkButton($"/albums/{id}/rename", "albums.rename", ButtonKind.Outline) { IconName = "edit", Dialog = true });
            page.Action(new LinkButton($"/albums/{id}/delete", "albums.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true });
        }
        if (_data.Rows.Count == 0) { page.Add(new EmptyState(Ic.Image, "albums.no_photos", _canWrite && album.Mine ? "albums.no_photos_text" : null)); return; }
        page.Add(new Muted(new Days(album)));
        page.Add(new PhotoGrid(_data.Rows) { Headings = album.Sort != "hand" });
        if (_data.Next is { } next) page.Add(new Pager($"/albums/{id}?after={next}"));
    }

    /// <summary>"12 pictures · Sat 4 May – Sun 5 May".</summary>
    private sealed class Days(AlbumRow album) : IComponent
    {
        public void Write(ref Html h)
        {
            if (album.Photos == 1) h.T("albums.one"); else h.T("albums.count", ("n", album.Photos.ToString(CultureInfo.InvariantCulture)));
            if (album.From is not { } from || album.To is not { } to) return;
            h.Text(" · "); h.ShortDate(from);
            if (from != to) { h.Text(" – "); h.ShortDate(to); }
        }
    }
}

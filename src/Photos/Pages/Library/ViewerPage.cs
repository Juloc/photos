using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;

namespace Photos.Library;

/// <summary>
/// The viewer of one photo: the picture large (the viewer copy of the door, or a placeholder while it is made), the way to the newer and the older photo as plain links by the order of the timeline, a strip of the neighbours, the facts (day and time,
/// place as text, camera, size, file name) and the actions: favourite, download the original, move to the bin. A photo the caller does not see is 404.
/// </summary>
[Page("/p/{asset:guid}", PhotoPermissions.Read)]
public sealed class ViewerPage(ReadViewer read) : Page
{
    private ViewerData _p = null!;
    private bool _canWrite;
    private string _here = "/";

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(PhotoPermissions.Write);
        _here = c.Here;
        var result = await c.Run(read, c.RouteGuid("asset") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _p = result.Value;
    }

    public override void Define(PageBody page)
    {
        var id = _p.Asset;
        page.Title("photos.viewer").Back("/").KeepTitle().Layout("viewer");
        page.Add(new Stage(_p));
        if (!_p.HasOriginal) page.Add(Notice.Warn("photos.original_missing"));
        page.Add(new Strip(_p));
        page.Add(new Card("photos.facts", new Facts(_p, _canWrite, _here)));
        if (!_canWrite) return;
        page.Add(new El(Tag.Div,
            new LinkButton($"/p/{id}/albums", "albums.add_to", ButtonKind.Outline) { IconName = Ic.Plus, Dialog = true },
            new PostButton($"/p/{id}/favourite", _p.Favourite ? "photos.unfavourite" : "photos.favourite") { Kind = ButtonKind.Outline, Mini = false, IconName = "heart", Fields = [("on", _p.Favourite ? "0" : "1"), ("next", _here)] },
            _p.HasOriginal ? new LinkButton($"/p/{id}/original", "photos.download", ButtonKind.Outline) { IconName = "download" } : (IComponent)new Text(""),
            new PostButton($"/p/{id}/trash", "photos.to_bin") { Kind = ButtonKind.QuietDanger, Mini = false, IconName = Ic.Trash, Fields = [("next", _p.Older.Count > 0 ? "/p/" + _p.Older[0].Asset : _p.Newer.Count > 0 ? "/p/" + _p.Newer[^1].Asset : "/")] }).Class("cluster").Class("actions-row"));
    }

    /// <summary>The large picture (the viewer copy), or the calm placeholder while it is made.</summary>
    internal static void Picture(ref Html h, Guid asset, bool derived)
    {
        h.Open(Tag.Figure); h.Class("vw-photo"u8);
        if (derived) { h.Open(Tag.Img); h.SetUrl(Attr.Src, "/p/", asset, "/view"); h.Set(Attr.Alt, ""); h.Close(Tag.Img); }
        else { h.Open(Tag.Div); h.Class("vw-wait"u8); Icon.Write(ref h, Ic.Image); h.Open(Tag.P); h.T("photos.preparing"); h.Close(Tag.P); h.Close(Tag.Div); }
        h.Close(Tag.Figure);
    }

    /// <summary>The picture with the links to the newer and the older photo at its sides.</summary>
    private sealed class Stage(ViewerData p) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use("p/ViewerPage.css");
            h.Open(Tag.Div); h.Class("vw-stage"u8);
            Step(ref h, p.Newer.Count > 0 ? p.Newer[^1].Asset : null, "photos.newer", Ic.Left, "vw-prev"u8);
            Picture(ref h, p.Asset, p.Derived);
            Step(ref h, p.Older.Count > 0 ? p.Older[0].Asset : null, "photos.older", Ic.Right, "vw-next"u8);
            h.Close(Tag.Div);
        }

        private static void Step(ref Html h, Guid? to, string label, string icon, ReadOnlySpan<byte> cls)
        {
            if (to is not { } id) return;
            h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Class("icon-only"u8); h.Class("vw-step"u8); h.Class(cls); h.SetUrl(Attr.Href, "/p/", id); h.AttrT(Attr.AriaLabel, label); h.AttrT(Attr.Title, label);
            Icon.Write(ref h, icon);
            h.Close(Tag.A);
        }
    }

    /// <summary>The strip of the neighbours (newer ones left, this photo marked, older ones right).</summary>
    private sealed class Strip(ViewerData p) : IComponent
    {
        public void Write(ref Html h)
        {
            if (p.Newer.Count + p.Older.Count == 0) return;
            h.Open(Tag.Nav); h.Class("vw-strip"u8); h.AttrT(Attr.AriaLabel, "photos.neighbours");
            foreach (var n in p.Newer) One(ref h, n.Asset, n.Derived, false);
            One(ref h, p.Asset, p.Derived, true);
            foreach (var n in p.Older) One(ref h, n.Asset, n.Derived, false);
            h.Close(Tag.Nav);
        }

        private static void One(ref Html h, Guid asset, bool derived, bool current)
        {
            h.Open(Tag.A); h.Class("ph-tile"u8); h.Class("vw-thumb"u8); if (!derived) h.Class("ph-wait"u8);
            if (current) h.Class("vw-current"u8);
            h.SetUrl(Attr.Href, "/p/", asset); h.AttrT(Attr.AriaLabel, "photos.open");
            if (derived) { h.Open(Tag.Img); h.SetUrl(Attr.Src, "/p/", asset, "/tile"); h.Set(Attr.Alt, ""); h.Close(Tag.Img); } else Icon.Write(ref h, Ic.Image);
            h.Close(Tag.A);
        }
    }

    private sealed class Facts(ViewerData p, bool canWrite, string here) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Dl); h.Class("facts"u8);
            h.Open(Tag.Dt); h.T("photos.fact_day"); h.Close(Tag.Dt);
            h.Open(Tag.Dd);
            if (p.DayKnown || p.DayFromFile) h.T("photos.fulldate", ("weekday", h.Plain("weekday." + ((int)p.ShownAt.DayOfWeek).ToString(CultureInfo.InvariantCulture))), ("day", p.ShownAt.Day.ToString(CultureInfo.InvariantCulture)),
                ("month", h.Plain("monthname." + p.ShownAt.Month.ToString(CultureInfo.InvariantCulture))), ("year", p.ShownAt.Year.ToString(CultureInfo.InvariantCulture)), ("time", p.ShownAt.ToString("HH:mm", CultureInfo.InvariantCulture)));
            else h.T("photos.undated");
            if (p.DayFromFile) { h.Text(" · "); h.T("photos.day_from_file"); }
            h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("photos.fact_place"); h.Close(Tag.Dt);
            h.Open(Tag.Dd);
            if (p.Lat is { } lat && p.Lon is { } lon) h.Text(lat.ToString("0.#####", CultureInfo.InvariantCulture) + ", " + lon.ToString("0.#####", CultureInfo.InvariantCulture)); else h.T("photos.no_place");
            h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("photos.fact_camera"); h.Close(Tag.Dt);
            h.Open(Tag.Dd);
            var camera = string.Join(" · ", new[] { p.Camera, p.Lens }.Where(x => !string.IsNullOrWhiteSpace(x)));
            if (camera.Length > 0) { h.Text(camera); h.Text(" · "); }
            if (p.Width is { } w && p.Height is { } ht) h.Text(w.ToString(CultureInfo.InvariantCulture) + " × " + ht.ToString(CultureInfo.InvariantCulture)); else h.T("photos.unknown");
            h.Close(Tag.Dd);
            if (p.Folder is { } folder)
            {
                h.Open(Tag.Dt); h.T("photos.fact_folder"); h.Close(Tag.Dt);
                h.Open(Tag.Dd); h.Text(folder); h.Text(" · "); h.T("photos.folder_note"); h.Close(Tag.Dd);
            }
            if (p.Caption.Length > 0) { h.Open(Tag.Dt); h.T("photos.fact_caption"); h.Close(Tag.Dt); h.Open(Tag.Dd); h.Text(p.Caption); h.Close(Tag.Dd); }
            if (p.Tags.Count > 0) { h.Open(Tag.Dt); h.T("photos.fact_tags"); h.Close(Tag.Dt); h.Open(Tag.Dd); h.Text(string.Join(", ", p.Tags)); h.Close(Tag.Dd); }
            foreach (var album in p.Albums)
            {
                h.Open(Tag.Dt); h.T("albums.album"); h.Close(Tag.Dt);
                h.Open(Tag.Dd);
                h.Open(Tag.A); h.SetUrl(Attr.Href, "/albums/", album.Id); h.Text(album.Title); h.Close(Tag.A);
                if (canWrite && album.Mine)
                {
                    h.Open(Tag.Div); h.Class("cluster"u8);
                    if (!album.Cover) new PostButton($"/albums/{album.Id}/cover", "albums.use_as_cover") { Kind = ButtonKind.Quiet, Fields = [("photo", p.Asset.ToString()), ("next", here)] }.Write(ref h);
                    new PostButton($"/albums/{album.Id}/remove", "albums.take_out") { Kind = ButtonKind.Quiet, Fields = [("photo", p.Asset.ToString()), ("next", here)] }.Write(ref h);
                    h.Close(Tag.Div);
                }
                h.Close(Tag.Dd);
            }
            h.Open(Tag.Dt); h.T("photos.fact_file"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); h.Text(p.FileName.Length > 0 ? p.FileName : "-"); h.Text(" · "); h.Bytes(p.Bytes); h.Close(Tag.Dd);
            h.Close(Tag.Dl);
        }
    }
}

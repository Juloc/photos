using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Files;
using Photos.Sources;

namespace Photos.Library;

/// <summary>
/// The original as a download (an attachment with its own name and the type its bytes said), behind the same view as everything of a photo. From the originals tree as it was uploaded; a picture of a folder is read from the drive through the
/// gate, only from a source of the person's own and only when the file is still what was read then. When the drive does not answer, or the file is gone, this is a plain page that says so, with the small copy.
/// </summary>
[Page("/p/{asset:guid}/original", PhotoPermissions.Read)]
public sealed class OriginalPage(OpenPhoto open, OriginalsRoot root, SourceAccess access) : Page
{
    private OpenedPhoto _photo = null!;
    private string _problem = "";

    public override async ValueTask Load(PageContext c)
    {
        var found = await c.Run(open, c.RouteGuid("asset") ?? Guid.Empty);
        if (!found.Ok) { c.Fail(found.Error!); return; }
        _photo = found.Value;
        var type = FileKinds.IsImage(_photo.MediaType) ? _photo.MediaType : FileKinds.Binary;
        var original = await Originals.OpenAsync(_photo, root, access, c.Ct);
        if (original.Content is { } content)
        {
            var name = !string.IsNullOrWhiteSpace(_photo.FileName) ? _photo.FileName : Path.GetFileName(_photo.Path ?? _photo.Places[0].Path);
            c.File(FileAnswer.Stream(content, type, name, original.Length));
            return;
        }
        if (_photo.Path is not null) { c.Fail(Error.NotFound()); return; }
        _problem = original.Unreachable ? "photos.drive_unreachable" : "photos.original_missing";
        c.Respond(original.Unreachable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound);
    }

    public override void Define(PageBody page)
    {
        page.Title("photos.viewer").Back("/p/" + _photo.Asset).Layout("narrow stack");
        page.Add(Notice.Warn(_problem));
        page.Add(new SmallCopy(_photo.Asset, _photo.Derived));
    }

    private sealed class SmallCopy(Guid asset, bool derived) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use("p/ViewerPage.css");
            ViewerPage.Picture(ref h, asset, derived);
        }
    }
}

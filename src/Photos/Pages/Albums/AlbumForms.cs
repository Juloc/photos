using Base.Core;
using Base.Service;
using Base.Ui;
using Photos.Library;

namespace Photos.Albums;

/// <summary>A new album: its name, in a dialog that is also a page.</summary>
[Page("/albums/new", PhotoPermissions.Write, MaxBody = 4096)]
public sealed class NewAlbumPage(CreateAlbum create) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) =>
        page.AddDialog(new FormDialog<object?>("albums.new_title", "/albums/new", "/albums", null, _ => [new FormControl("title", "albums.name", Form, maxLength: AlbumLimits.MaxTitle).Required().Autofocus()]) { SubmitKey = "albums.create" });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(create, new CreateAlbumInput(form.Get("title")));
        if (result.Ok) return PageResult.Redirect("/albums/" + result.Value.Album, "albums.hint_created");
        return result.Error!.Fields is null ? PageResult.From(result.Error!) : PageResult.Again(result.Error!);
    }
}

/// <summary>Another name for an album of the person.</summary>
[Page("/albums/{id:guid}/rename", PhotoPermissions.Write, MaxBody = 4096)]
public sealed class RenameAlbumPage(ReadAlbum read, RenameAlbum rename) : Page
{
    private AlbumRow _album = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new AlbumQuery(c.RouteGuid("id") ?? Guid.Empty, Limit: 1));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (!result.Value.Album.Mine) { c.Fail(Error.NotFound()); return; }
        _album = result.Value.Album;
    }

    public override void Define(PageBody page) =>
        page.AddDialog(new FormDialog<string>("albums.rename_title", $"/albums/{_album.Id}/rename", $"/albums/{_album.Id}", _album.Title,
            title => [new FormControl("title", "albums.name", Form, maxLength: AlbumLimits.MaxTitle, start: title).Required().Autofocus()]));

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(rename, new RenameAlbumInput(id, form.Get("title")));
        if (result.Ok) return PageResult.Redirect("/albums/" + id, "albums.hint_renamed");
        return result.Error!.Fields is null ? PageResult.From(result.Error!) : PageResult.Again(result.Error!);
    }
}

/// <summary>The short question before an album is deleted (its pictures stay), and the post that does it.</summary>
[Page("/albums/{id:guid}/delete", PhotoPermissions.Write, MaxBody = 4096)]
public sealed class DeleteAlbumPage(ReadAlbum read, DeleteAlbum delete) : Page
{
    private AlbumRow _album = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new AlbumQuery(c.RouteGuid("id") ?? Guid.Empty, Limit: 1));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (!result.Value.Album.Mine) { c.Fail(Error.NotFound()); return; }
        _album = result.Value.Album;
    }

    public override void Define(PageBody page) =>
        page.AddDialog(new Confirm("albums.delete_title", "albums.delete_text", "name", _album.Title, "albums.delete", $"/albums/{_album.Id}/delete", $"/albums/{_album.Id}") { IconName = Ic.Trash });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(delete, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/albums", "albums.hint_deleted") : PageResult.From(result.Error!);
    }
}

/// <summary>"Add to album" of the viewer: one of the person's albums, or a new one with its name.</summary>
[Page("/p/{asset:guid}/albums", PhotoPermissions.Write, MaxBody = 4096)]
public sealed class AddToAlbumPage(ReadViewer viewer, ListAlbums list, AddToAlbum add, CreateAlbum create) : Page
{
    private Guid _asset;
    private Choice[] _choices = [];

    public override async ValueTask Load(PageContext c)
    {
        _asset = c.RouteGuid("asset") ?? Guid.Empty;
        var photo = await c.Run(viewer, _asset);
        if (!photo.Ok) { c.Fail(photo.Error!); return; }
        var albums = await c.Run(list, default);
        if (!albums.Ok) { c.Fail(albums.Error!); return; }
        var taken = photo.Value.Albums.Select(a => a.Id).ToHashSet();
        _choices = [.. albums.Value.Where(a => a.Mine && !taken.Contains(a.Id)).Select(a => new Choice(a.Id.ToString(), "", Text: a.Title)), new Choice("", "albums.new")];
    }

    public override void Define(PageBody page) =>
        page.AddDialog(new FormDialog<object?>("albums.add_title", $"/p/{_asset}/albums", $"/p/{_asset}", null, _ =>
        [
            new FormSelect("album", "albums.album", Form, _choices),
            new FormControl("title", "albums.new_name", Form, maxLength: AlbumLimits.MaxTitle).Hint("albums.new_name_hint"),
        ]) { SubmitKey = "albums.add" });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var asset = c.RouteGuid("asset") ?? Guid.Empty;
        Error? error;
        if (Guid.TryParse(form.Get("album"), out var album))
        {
            var added = await c.Run(add, new AlbumPhotosInput(album, [asset]));
            error = added.Ok ? null : added.Error;
        }
        else
        {
            var made = await c.Run(create, new CreateAlbumInput(form.Get("title"), [asset]));
            error = made.Ok ? null : made.Error;
        }
        if (error is null) return PageResult.Redirect("/p/" + asset, "albums.hint_added");
        return error.Fields is null ? PageResult.From(error) : PageResult.Again(error);
    }
}

/// <summary>Takes a picture out of an album (a form post of the viewer; no page of its own).</summary>
[Page("/albums/{id:guid}/remove", PhotoPermissions.Write, PostOnly = true, MaxBody = 4096)]
public sealed class RemoveFromAlbumPage(RemoveFromAlbum remove) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (!Guid.TryParse(form.Get("photo"), out var photo)) return PageResult.From(Error.NotFound());
        var result = await c.Run(remove, new AlbumPhotosInput(id, [photo]));
        return result.Ok ? PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("next")) ?? "/albums/" + id, "albums.hint_removed") : PageResult.From(result.Error!);
    }
}

/// <summary>Makes a picture of an album its cover (a form post of the viewer; no page of its own).</summary>
[Page("/albums/{id:guid}/cover", PhotoPermissions.Write, PostOnly = true, MaxBody = 4096)]
public sealed class AlbumCoverPage(SetAlbumCover cover) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (!Guid.TryParse(form.Get("photo"), out var photo)) return PageResult.From(Error.NotFound());
        var result = await c.Run(cover, new CoverInput(id, photo));
        return result.Ok ? PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("next")) ?? "/albums/" + id, "albums.hint_cover") : PageResult.From(result.Error!);
    }
}

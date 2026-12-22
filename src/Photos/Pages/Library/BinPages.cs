using Base.Core;
using Base.Service;
using Base.Ui;

namespace Photos.Library;

/// <summary>Moves a photo to the bin at once (no question; the toast says what happened and offers Undo for a few seconds). <c>next</c> is the page to land on. No page of its own (a get answers 405).</summary>
[Page("/p/{asset:guid}/trash", PhotoPermissions.Write, PostOnly = true, MaxBody = 4096)]
public sealed class TrashPage(MoveToBin move) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("asset") ?? Guid.Empty;
        var result = await c.Run(move, new PhotosInput([id]));
        if (!result.Ok) return PageResult.From(result.Error!);
        var next = RequestChecks.LocalOrNull(form.Get("next")) ?? "/";
        if (next.StartsWith("/p/" + id, StringComparison.Ordinal)) next = "/";
        return PageResult.Redirect(next, result.Value.FromFolder ? "photos.hint_hidden" : "photos.hint_binned", action: new HintAction($"/p/{id}/restore", "common.undo", Post: true));
    }
}

/// <summary>Takes a photo out of the bin (the Undo of the toast and the button of the bin). <c>next</c> is where to land; by default the photo itself.</summary>
[Page("/p/{asset:guid}/restore", PhotoPermissions.Write, PostOnly = true, MaxBody = 4096)]
public sealed class RestorePage(RestoreFromBin restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("asset") ?? Guid.Empty;
        var result = await c.Run(restore, new PhotosInput([id]));
        return result.Ok ? PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("next")) ?? "/p/" + id, "photos.hint_restored") : PageResult.From(result.Error!);
    }
}

/// <summary>The question before a photo of the bin is removed for good (it cannot be undone), and the post that does it. Only a photo that is in the caller's bin; anything else is 404.</summary>
[Page("/p/{asset:guid}/delete", PhotoPermissions.Write, MaxBody = 4096)]
public sealed class DeleteNowPage(DeleteForever delete) : Page
{
    private Guid _id;

    public override ValueTask Load(PageContext c) { _id = c.RouteGuid("asset") ?? Guid.Empty; return ValueTask.CompletedTask; }

    public override void Define(PageBody page) =>
        page.AddDialog(new Confirm("photos.delete_title", "photos.delete_text", null, null, "common.delete_for_good", $"/p/{_id}/delete", "/bin") { IconName = Ic.Trash });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(delete, new PhotosInput([c.RouteGuid("asset") ?? Guid.Empty]));
        return result.Ok ? PageResult.Redirect("/bin", result.Value.Hidden > 0 ? "photos.hint_hidden" : "photos.hint_deleted") : PageResult.From(result.Error!);
    }
}

/// <summary>The bin: the photos the person moved there, with the day they go for good (30 days after), a button to put each back and one to remove it now (after a question).</summary>
[Page("/bin", PhotoPermissions.Read)]
public sealed class BinPage(ReadBin read) : Page
{
    private IReadOnlyList<BinRow> _rows = [];
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(PhotoPermissions.Write);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _rows = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("photos.bin").Sub("photos.bin_sub").Back("/");
        if (_rows.Count == 0) { page.Add(new EmptyState(Ic.Trash, "photos.bin_empty", "photos.bin_empty_text")); return; }
        page.Add(new BinList(_rows, _canWrite));
    }

    private sealed class BinList(IReadOnlyList<BinRow> rows, bool canWrite) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use("p/PhotoGrid.css");
            h.Open(Tag.Ul); h.Class("ph-bin"u8);
            foreach (var row in rows)
            {
                h.Open(Tag.Li);
                PhotoGrid.Tile(ref h, row.Asset, false, row.Derived, "/p/");
                h.Open(Tag.Div); h.Class("ph-bin-text"u8);
                h.Open(Tag.P); h.T(row.FromFolder ? "photos.bin_hides" : "photos.bin_goes", ("when", h.StampText(row.DeletedAt + Base.Data.Bin.Keep))); h.Close(Tag.P);
                if (canWrite)
                {
                    h.Open(Tag.Div); h.Class("cluster"u8);
                    new PostButton($"/p/{row.Asset}/restore", "photos.restore") { Kind = ButtonKind.Outline, IconName = Ic.Refresh, Fields = [("next", "/bin")] }.Write(ref h);
                    new PostButton($"/p/{row.Asset}/delete", "photos.delete_now") { Kind = ButtonKind.QuietDanger, IconName = Ic.Trash, ConfirmHref = $"/p/{row.Asset}/delete" }.Write(ref h);
                    h.Close(Tag.Div);
                }
                h.Close(Tag.Div);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }
    }
}

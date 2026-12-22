using Base.Core;
using Base.Service;
using Base.Ui;
using Photos.Library;

namespace Photos.Sources;

/// <summary>"Read now" (a post; no page of its own).</summary>
[Page("/sources/{id:guid}/read", PhotoPermissions.Write, PostOnly = true, MaxBody = 4096)]
public sealed class ReadSourcePage(ScanSource scan) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(scan, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/sources", result.Value ? "sources.hint_reading" : "sources.hint_busy") : PageResult.From(result.Error!);
    }
}

/// <summary>The person's yes before much of a source is marked as missing (a post; no page of its own: the question stands on the sources page).</summary>
[Page("/sources/{id:guid}/missing", PhotoPermissions.Write, PostOnly = true, MaxBody = 4096)]
public sealed class MissingSourcePage(ConfirmMissing confirm) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(confirm, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/sources", result.Value ? "sources.hint_reading" : "sources.hint_busy") : PageResult.From(result.Error!);
    }
}

/// <summary>The short question before a source is removed, and the post that does it.</summary>
[Page("/sources/{id:guid}/remove", PhotoPermissions.Sources, MaxBody = 4096)]
public sealed class RemoveSourcePage(ListSources list, RemoveSource remove) : Page
{
    private Guid _id;
    private string _folder = "";

    public override async ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(list, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.FirstOrDefault(r => r.Id == _id) is { } row) _folder = row.Folder; else c.Fail(Error.NotFound());
    }

    public override void Define(PageBody page) =>
        page.AddDialog(new Confirm("sources.remove_title", "sources.remove_text", "folder", _folder, "sources.remove", $"/sources/{_id}/remove", "/sources") { IconName = Ic.Trash });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(remove, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/sources", "sources.hint_removed") : PageResult.From(result.Error!);
    }
}

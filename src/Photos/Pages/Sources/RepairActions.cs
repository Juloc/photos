using Base.Service;
using Base.Ui;
using Photos.Library;

namespace Photos.Sources;

/// <summary>"Make missing small pictures again" (a post; no page of its own).</summary>
[Page("/sources/rebuild", PhotoPermissions.Write, PostOnly = true, MaxBody = 4096)]
public sealed class RebuildPicturesPage(RebuildPictures rebuild) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(rebuild, default);
        return result.Ok ? PageResult.Redirect("/sources", result.Value ? "sources.hint_rebuild" : "sources.hint_rebuild_busy") : PageResult.From(result.Error!);
    }
}

/// <summary>An administrator takes the copies without a row into a person's library (a post; no page of its own).</summary>
[Page("/sources/recover", PhotoPermissions.Sources, PostOnly = true, MaxBody = 4096)]
public sealed class TakeBackCopiesPage(TakeBackCopies take) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(take, Guid.TryParse(form.Get("person"), out var person) ? person : Guid.Empty);
        if (!result.Ok) return PageResult.From(result.Error!);
        return PageResult.Redirect("/sources", result.Value ? "sources.hint_recover" : "sources.hint_recover_busy");
    }
}

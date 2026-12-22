using Base.Core;
using Base.Service;
using Base.Ui;

namespace Photos.Library;

/// <summary>The favourite mark of a photo (a form post of the viewer; no page of its own, a get answers 405). Another person's photo is 404.</summary>
[Page("/p/{asset:guid}/favourite", PhotoPermissions.Write, PostOnly = true, MaxBody = 4096)]
public sealed class FavouritePage(SetFavourite set) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("asset") ?? Guid.Empty;
        var on = form.Get("on") == "1";
        var result = await c.Run(set, new FavouriteInput([id], on));
        if (!result.Ok) return PageResult.From(result.Error!);
        return PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("next")) ?? "/p/" + id, on ? "photos.hint_favourite" : "photos.hint_unfavourite");
    }
}

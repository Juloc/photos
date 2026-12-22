using System.Net;
using System.Text;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Files;

namespace Photos.Library;

/// <summary>The zip of an album, and of chosen pictures, as a download (an attachment that is made while it is sent).</summary>
internal static class ZipAnswer
{
    public static FileAnswer Of(ZipPlan plan, Guid? album, Caller caller, ZipDownload zip, TextCatalog texts)
    {
        var words = texts.For(caller.Language);
        string Word(string key) => WebUtility.HtmlDecode(Encoding.UTF8.GetString(words.Get(key)));
        var request = new ZipRequest(caller.UserId, album, plan.Assets, Word("photos.zip_note_name"), Word("photos.zip_note_intro"));
        return FileAnswer.Stream(zip.Open(request), "application/zip", (plan.Title ?? Word("photos.zip_name")) + ".zip");
    }
}

/// <summary>Downloads an album. An album the person does not see is 404.</summary>
[Page("/albums/{id:guid}/zip", PhotoPermissions.Read)]
public sealed class AlbumZipPage(PrepareZip prepare, ZipDownload zip, TextCatalog texts) : Page
{
    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var plan = await c.Run(prepare, new ZipInput(Album: id));
        if (!plan.Ok) { c.Fail(plan.Error!); return; }
        c.File(ZipAnswer.Of(plan.Value, id, c.Caller!, zip, texts));
    }

    public override void Define(PageBody page) { }
}

/// <summary>Downloads the chosen pictures (the fields <c>p</c> of a form post); no page of its own.</summary>
[Page("/zip", PhotoPermissions.Read, PostOnly = true, MaxBody = 200_000)]
public sealed class ChosenZipPage(PrepareZip prepare, ZipDownload zip, TextCatalog texts) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ids = form.GetAll("p").Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToArray();
        var plan = await c.Run(prepare, new ZipInput(Photos: ids));
        return plan.Ok ? PageResult.File(ZipAnswer.Of(plan.Value, null, c.Caller!, zip, texts)) : PageResult.From(plan.Error!);
    }
}

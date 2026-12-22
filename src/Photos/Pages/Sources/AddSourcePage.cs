using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Photos.Library;

namespace Photos.Sources;

/// <summary>
/// A new source: a folder from the list of the last look (never a typed path) and whose library it fills. The look itself is a job that "add folder" and "look again" start; while it goes on the page shows its progress.
/// </summary>
[Page("/sources/add", PhotoPermissions.Sources, MaxBody = 4096)]
public sealed class AddSourcePage(ReadSourceChoices read, LookForFolders look, AddSource add, JobRuns runs, TimeProvider clock) : Page
{
    private SourceChoices _choices = new(null, [], null, []);
    private StepJobView? _looking;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _choices = result.Value;
        if (_choices is { State: "looking", Run: { } run } && await runs.ReadViewAsync(run, c.Ct) is { } found) _looking = found.View;
    }

    public override void Define(PageBody page)
    {
        page.Title("sources.add_title").Back("/sources").Layout("narrow stack");
        if (_looking is not null)
        {
            page.Add(new JobPanel(_looking, "/api/photos/source-runs/" + _choices.Run!.Value.ToString(CultureInfo.InvariantCulture)) { Now = clock.GetUtcNow() });
            return;
        }
        var again = new PostButton("/sources/add", "sources.look_again") { Kind = ButtonKind.Outline, Mini = false, IconName = Ic.Refresh, Fields = [("do", "look")] };
        if (_choices.Folders.Count == 0)
        {
            page.Add(Notice.Info(_choices.State is null or "ok" or "looking" ? "sources.look_first" : "sources.look_" + _choices.State));
            page.Add(again);
            return;
        }
        page.Add(new Card(null,
            new El(Tag.P, new T("sources.add_intro")),
            new Form("/sources/add",
                new FormSelect("folder", "sources.folder", Form, [.. _choices.Folders.Select(f => new Choice(f, "", Text: f))]),
                new FormSelect("person", "sources.person", Form, [.. _choices.People.Select(p => new Choice(p.Person.ToString(), "", Text: p.Name))]),
                new Button("sources.add", ButtonKind.Primary) { IconName = Ic.Plus })));
        page.Add(again);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") == "look")
        {
            var looked = await c.Run(look, default);
            return looked.Ok ? PageResult.Redirect("/sources/add") : PageResult.From(looked.Error!);
        }
        var result = await c.Run(add, new AddSourceInput(form.Get("folder"), Guid.TryParse(form.Get("person"), out var person) ? person : Guid.Empty));
        return result.Ok ? PageResult.Redirect("/sources", "sources.hint_added") : result.Error!.Fields is null ? PageResult.From(result.Error!) : PageResult.Again(result.Error!);
    }
}

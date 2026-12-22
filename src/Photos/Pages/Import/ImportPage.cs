using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Photos.Library;
using Photos.Sources;

namespace Photos.Import;

/// <summary>
/// "Umzug von Google": how to ask Google for the export, the choice of the folder with its zips, the progress while it runs, and at the end the numbers in words and what could not be read. Only the caller's own move is shown. The page reads
/// rows only, never the drive.
/// </summary>
[Page("/import", PhotoPermissions.Write, MaxBody = 4096)]
// the view is one batch; a move or a look that goes on adds the two reads of its progress run
[Budget(Trips = 6)]
public sealed class ImportPage(ReadImport read, StartImport start, LookForImportFolders look, JobRuns runs, TimeProvider clock) : Page
{
    private ImportView _view = new("", null, null, null, 0, 0, 0, 0, "", 0, 0, [], [], null, null);
    private StepJobView? _moving, _looking;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        if (_view.State is "running" or "waiting" && _view.Run is { } run && await runs.ReadViewAsync(run, c.Ct) is { } moving) _moving = moving.View;
        else if (_view is { FoldersState: "looking", LookRun: { } lookRun } && await runs.ReadViewAsync(lookRun, c.Ct) is { } looking) _looking = looking.View;
    }

    public override void Define(PageBody page)
    {
        page.Title("import.title").Sub("import.sub").Back("/sources").Layout("narrow stack");
        if (_view.State is "running" or "waiting")
        {
            if (_view.State == "waiting") page.Add(Notice.Info("import.wait." + (_view.Problem == "room" ? "room" : "unreachable")));
            page.Add(new El(Tag.P, new Say("import.from", ("folder", _view.Folder ?? ""))));
            if (_moving is not null) page.Add(new JobPanel(_moving, Address(_view.Run!.Value)) { Now = clock.GetUtcNow() });
            return;
        }
        if (_looking is not null)
        {
            page.Add(new JobPanel(_looking, Address(_view.LookRun!.Value)) { Now = clock.GetUtcNow() });
            return;
        }
        if (_view.State == "done") page.Add(new Card("import.done", new Result(_view)));
        if (_view.State == "failed") page.Add(Notice.Warn("import.problem." + (_view.Problem is "no_zips" or "changed" or "too_big" ? _view.Problem : "failed")));
        page.Add(new Card("import.how",
            new TextSteps(new T("import.step1"), new T("import.step2"), new T("import.step3"), new T("import.step4"), new T("import.step5"))));
        var again = new PostButton("/import", "sources.look_again") { Kind = ButtonKind.Outline, Mini = false, IconName = Ic.Refresh, Fields = [("do", "look")] };
        if (_view.Folders.Count == 0)
        {
            page.Add(Notice.Info(_view.FoldersState is null or "ok" or "looking" ? "import.look_first" : "sources.look_" + _view.FoldersState));
            page.Add(again);
            return;
        }
        page.Add(new Card("import.choose",
            new El(Tag.P, new T("import.choose_intro")),
            new Form("/import",
                new FormSelect("folder", "sources.folder", Form, // the folder of the last move first, so "run it again" means that one
                    [.. _view.Folders.OrderBy(f => f == _view.Folder ? 0 : 1).Select(f => new Choice(f, "", Text: f))]),
                new Button(_view.State.Length > 0 ? "import.again" : "import.start", ButtonKind.Primary) { IconName = Ic.Download })));
        page.Add(again);
    }

    private static string Address(long run) => "/api/photos/source-runs/" + run.ToString(CultureInfo.InvariantCulture);

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") == "look")
        {
            var looked = await c.Run(look, default);
            return looked.Ok ? PageResult.Redirect("/import") : PageResult.From(looked.Error!);
        }
        var result = await c.Run(start, new StartImportInput(form.Get("folder") ?? ""));
        if (!result.Ok) return result.Error!.Fields is null ? PageResult.From(result.Error!) : PageResult.Again(result.Error!);
        return PageResult.Redirect("/import", result.Value ? "import.hint_started" : "import.hint_busy");
    }

    /// <summary>The numbers in words, and the files that could not be read by their names.</summary>
    private sealed class Result(ImportView view) : IComponent
    {
        public void Write(ref Html h)
        {
            new Facts(
                ("import.added", Number(view.Added)), ("import.present", Number(view.Present)), ("import.albums", Number(view.Albums)),
                ("import.unsupported", new Unsupported(view.Unsupported, view.UnsupportedKinds)), ("import.without_json", Number(view.WithoutJson)), ("import.failed", Number(view.Failed))).Write(ref h);
            if (view.Unsupported > 0) { h.Open(Tag.P); h.T("import.unsupported_later"); h.Close(Tag.P); }
            if (view.FailedNames.Count == 0) return;
            h.Open(Tag.P); h.T("import.failed_names"); h.Close(Tag.P);
            h.Open(Tag.Ul);
            foreach (var name in view.FailedNames) { h.Open(Tag.Li); h.Text(name); h.Close(Tag.Li); }
            h.Close(Tag.Ul);
        }

        private static Text Number(int n) => new(n.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>"160 (120 HEIC, 40 MP4)".</summary>
    private sealed class Unsupported(int total, string kinds) : IComponent
    {
        public void Write(ref Html h)
        {
            var named = SourceKinds.Words(kinds);
            h.Text(total.ToString(CultureInfo.InvariantCulture) + (named.Length > 0 ? $" ({named})" : ""));
        }
    }
}

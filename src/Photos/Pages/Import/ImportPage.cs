using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Photos.Library;
using Photos.Sources;

namespace Photos.Import;

/// <summary>
/// "Umzug von Google": how to ask Google for the export, the progress and numbers of a move, and for an administrator the choice of the folder with its zips and of the person it is for. A member sees only their own move and never a folder's name.
/// The page reads rows only, never the drive.
/// </summary>
[Page("/import", PhotoPermissions.Read, MaxBody = 4096)]
// the view is one batch; each move or look that goes on adds the two reads of its progress run
[Budget(Trips = 9)]
public sealed class ImportPage(ReadImport read, StartImport start, LookForFolders look, JobRuns runs, TimeProvider clock) : Page
{
    private ImportView _view = new([], false, [], [], null, null);
    private readonly List<(ImportRow Row, StepJobView View)> _moving = [];
    private StepJobView? _looking;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        foreach (var row in _view.Imports.Where(r => r.State is "running" or "waiting").Take(3))
            if (row.Run is { } run && await runs.ReadViewAsync(run, c.Ct) is { } found) _moving.Add((row, found.View));
        if (_view is { FoldersState: "looking", LookRun: { } lookRun } && await runs.ReadViewAsync(lookRun, c.Ct) is { } looking) _looking = looking.View;
    }

    public override void Define(PageBody page)
    {
        page.Title("import.title").Sub("import.sub").Back("/sources").Layout("narrow stack");
        foreach (var row in _view.Imports) Show(page, row);
        page.Add(new Card("import.how",
            new TextSteps(new T("import.step1"), new T("import.step2"), new T("import.step3"), new T("import.step4"), new T("import.step5"))));
        if (!_view.CanStart) return;
        if (_looking is not null)
        {
            page.Add(new JobPanel(_looking, Address(_view.LookRun!.Value)) { Now = clock.GetUtcNow() });
            return;
        }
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
                new FormSelect("folder", "sources.folder", Form, [.. _view.Folders.Select(f => new Choice(f, "", Text: f))]),
                new FormSelect("person", "sources.person", Form, [.. _view.People.Select(p => new Choice(p.Person.ToString(), "", Text: p.Name))]),
                new Button("import.start", ButtonKind.Primary) { IconName = Ic.Download })));
        page.Add(again);
    }

    private void Show(PageBody page, ImportRow row)
    {
        var whose = row.Mine ? null : new El(Tag.P, new Say("sources.for", ("name", row.Name)));
        var from = row.Folder is null ? null : new El(Tag.P, new Say("import.from", ("folder", row.Folder)));
        if (row.State is "running" or "waiting")
        {
            if (whose is not null) page.Add(whose);
            if (row.State == "waiting") page.Add(Notice.Info("import.wait." + (row.Problem == "room" ? "room" : "unreachable")));
            if (from is not null) page.Add(from);
            if (_moving.FirstOrDefault(m => m.Row.Person == row.Person).View is { } view) page.Add(new JobPanel(view, Address(row.Run!.Value)) { Now = clock.GetUtcNow() });
            return;
        }
        var parts = new List<IComponent>();
        if (whose is not null) parts.Add(whose);
        if (from is not null) parts.Add(from);
        if (row.State == "failed") parts.Add(Notice.Warn("import.problem." + (row.Problem is "no_zips" or "changed" or "too_big" ? row.Problem : "failed")));
        else parts.Add(new Result(row));
        page.Add(new Card(row.State == "failed" ? "import.stopped" : "import.done", [.. parts]));
    }

    private static string Address(long run) => "/api/photos/source-runs/" + run.ToString(CultureInfo.InvariantCulture);

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // both services ask for an administrator themselves
        if (form.Get("do") == "look")
        {
            var looked = await c.Run(look, default);
            return looked.Ok ? PageResult.Redirect("/import") : PageResult.From(looked.Error!);
        }
        var result = await c.Run(start, new StartImportInput(form.Get("folder") ?? "", Guid.TryParse(form.Get("person"), out var person) ? person : Guid.Empty));
        if (!result.Ok) return result.Error!.Fields is null ? PageResult.From(result.Error!) : PageResult.Again(result.Error!);
        return PageResult.Redirect("/import", result.Value ? "import.hint_started" : "import.hint_busy");
    }

    /// <summary>The numbers in words, and, of the person's own move, the files that could not be read by their names.</summary>
    private sealed class Result(ImportRow row) : IComponent
    {
        public void Write(ref Html h)
        {
            new Facts(
                ("import.added", Number(row.Added)), ("import.present", Number(row.Present)), ("import.albums", Number(row.Albums)),
                ("import.unsupported", new Unsupported(row.Unsupported, row.UnsupportedKinds)), ("import.without_json", Number(row.WithoutJson)), ("import.failed", Number(row.Failed))).Write(ref h);
            if (row.Unsupported > 0) { h.Open(Tag.P); h.T("import.unsupported_later"); h.Close(Tag.P); }
            if (row.FailedNames.Count == 0) return;
            h.Open(Tag.P); h.T("import.failed_names"); h.Close(Tag.P);
            h.Open(Tag.Ul);
            foreach (var name in row.FailedNames) { h.Open(Tag.Li); h.Text(name); h.Close(Tag.Li); }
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

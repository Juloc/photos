using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Photos.Library;

namespace Photos.Sources;

/// <summary>
/// Bildquellen: the folders that are read in place, each with its state, counts and last read, and "read now". An administrator also adds and removes them. The page shows rows only; it never touches the drive.
/// Above the folders, where the originals lie (from the list of mounts, the folder is not touched), what waits for the storage drive, copies that are damaged or without a row, and the button that makes lost small pictures again. While a read goes on, its progress stands below (the base's panel, which asks for news by itself).
/// </summary>
[Page("/sources", PhotoPermissions.Read)]
// a read that goes on adds the two reads of its progress run (the run and its events), for each source that is being read
[Budget(Trips = 9)]
public sealed class SourcesPage(ListSources list, ReadInbox inbox, JobRuns runs, TimeProvider clock, OriginalsRoot places, MountTable mounts) : Page
{
    private IReadOnlyList<SourceRow> _rows = [];
    private readonly List<(SourceRow Row, StepJobView View, long Run)> _reading = [];
    private InboxState _inbox = new(0, null, "ok", null, 0, null, [], 0, 0, []);
    private bool _admin, _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _admin = c.Allows(PhotoPermissions.Sources);
        _canWrite = c.Allows(PhotoPermissions.Write);
        var result = await c.Run(list, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _rows = result.Value;
        var waiting = await c.Run(inbox, default);
        if (!waiting.Ok) { c.Fail(waiting.Error!); return; }
        _inbox = waiting.Value;
        foreach (var row in _rows)
            if (row.State == "reading" && row.Run is { } run && await runs.ReadViewAsync(run, c.Ct) is { } found) _reading.Add((row, found.View, run));
    }

    public override void Define(PageBody page)
    {
        page.Title("sources.title");
        if (_admin) page.Action(new PostButton("/sources/add", "sources.add") { Kind = ButtonKind.Primary, Mini = false, IconName = Ic.Plus, Fields = [("do", "look")] });
        // where the tree was last found; before it ever was, where it is looked for first
        if (mounts.KindOf(_inbox.Root ?? places.MountPath) is var (network, type))
            page.Add(new El(Tag.P, new Say(network ? "sources.originals_network" : "sources.originals_own", ("type", type))));
        if (_inbox.Problems > 0) page.Add(new Card("sources.problems", new Problems(_inbox)));
        if (_inbox.Waiting > 0 || _inbox.MovedAgain > 0) page.Add(new Card("sources.inbox", new Waiting(_inbox)));
        if (_admin && _inbox.WithoutRow > 0)
            page.Add(new Card("sources.orphans",
                new El(Tag.P, new Say("sources.orphans_count", ("n", _inbox.WithoutRow.ToString(CultureInfo.InvariantCulture)))),
                new Form("/sources/recover",
                    new FormSelect("person", "sources.person", Form, [.. _inbox.People.Select(p => new Choice(p.Person.ToString(), "", Text: p.Name))]),
                    new Button("sources.orphans_take", ButtonKind.Primary) { IconName = Ic.Plus })));
        if (_canWrite) page.Add(new Card("import.title",
            new El(Tag.P, new T("import.link_text")),
            new LinkButton("/import", "import.open", ButtonKind.Outline) { IconName = Ic.Download }));
        if (_rows.Count == 0)
        {
            page.Add(new EmptyState(Ic.Folder, "sources.empty", _admin ? "sources.empty_text" : "sources.empty_member"));
            Rebuild(page);
            return;
        }
        var rows = _rows.Select(r => (IComponent)new ListRow(new Lead(Ic.Folder), new Name(r), new Line(r)) { Extra = [new More(r, _canWrite && (r.Mine || _admin), _admin)] });
        page.Add(new Card("sources.folders",
            new El(Tag.P, new T("sources.folders_sub")),
            new RowList(rows),
            new El(Tag.P, new T("sources.hide_note"))));
        foreach (var (row, view, run) in _reading)
        {
            page.Add(new El(Tag.H2, new Text(row.Folder)).Class("section-title"));
            page.Add(new JobPanel(view, "/api/photos/source-runs/" + run.ToString(CultureInfo.InvariantCulture)) { Now = clock.GetUtcNow() });
        }
        Rebuild(page);
    }

    private void Rebuild(PageBody page)
    {
        if (_canWrite) page.Add(new Card("sources.rebuild",
            new El(Tag.P, new T("sources.rebuild_text")),
            new PostButton("/sources/rebuild", "sources.rebuild_do") { Kind = ButtonKind.Outline, Mini = false, IconName = Ic.Refresh }));
    }

    /// <summary>What waits in the inbox, since when, and why when the drive is the reason.</summary>
    private sealed class Waiting(InboxState inbox) : IComponent
    {
        public void Write(ref Html h)
        {
            if (inbox.Waiting > 0)
            {
                h.Open(Tag.P);
                h.T("sources.inbox_count", ("n", inbox.Waiting.ToString(CultureInfo.InvariantCulture)), ("when", inbox.Since is { } since ? h.StampText(since) : ""));
                h.Close(Tag.P);
                if (inbox.Tree != "ok") Notice.Warn("sources.tree." + inbox.Tree).Write(ref h);
            }
            if (inbox.MovedAgain > 0) { h.Open(Tag.P); h.T("sources.moved_again", ("n", inbox.MovedAgain.ToString(CultureInfo.InvariantCulture))); h.Close(Tag.P); }
        }
    }

    /// <summary>Copies of the inbox that are missing or damaged: how many, since when, and their names.</summary>
    private sealed class Problems(InboxState inbox) : IComponent
    {
        public void Write(ref Html h)
        {
            Notice.Warn(new SayAt("sources.problems_count", "when", inbox.ProblemSince ?? default, ("n", inbox.Problems.ToString(CultureInfo.InvariantCulture)))).Write(ref h);
            h.Open(Tag.Ul);
            foreach (var name in inbox.ProblemNames) { h.Open(Tag.Li); h.Text(name); h.Close(Tag.Li); }
            h.Close(Tag.Ul);
        }
    }

    private static Badge State(string state) => state switch
    {
        "ok" => Badge.Ok("sources.state.ok"),
        "reading" => new Badge("sources.state.reading", BadgeKind.Info) { IconName = Ic.Refresh },
        "new" => Badge.Neutral("sources.state.new"),
        "confirm" => Badge.Wait("sources.state.confirm"),
        "unreachable" => Badge.Gone("sources.state.unreachable"),
        "empty" => Badge.Gone("sources.state.empty"),
        "unreadable" => Badge.Gone("sources.state.unreadable"),
        _ => Badge.Fail("sources.state.failed"),
    };

    /// <summary>The folder's name with its state right after it, so the lines below keep the whole width on a phone.</summary>
    private sealed class Name(SourceRow r) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Text(r.Folder);
            h.Text(" ");
            State(r.State).Write(ref h);
        }
    }

    /// <summary>The second line of a source: the counts and the last read, and whose library it fills when it is not the reader's own.</summary>
    private sealed class Line(SourceRow r) : IComponent
    {
        public void Write(ref Html h)
        {
            h.T("sources.pictures", ("n", r.Pictures));
            if (!r.Mine) { Dot(ref h); h.T("sources.for", "name", r.Library); }
            Dot(ref h);
            if (r.LastRead is { } at) h.T("sources.read_at", "when", h.StampText(at)); else h.T("sources.never_read");
            if (r.Added > 0) { Dot(ref h); h.T("sources.added_count", ("n", r.Added)); }
            if (r.Missing > 0) { Dot(ref h); h.T("sources.missing_count", ("n", r.Missing)); }
            if (r.Unsupported > 0)
            {
                Dot(ref h);
                var kinds = SourceKinds.Words(r.UnsupportedKinds);
                if (kinds.Length > 0) h.T("sources.unsupported_kinds", ("n", r.Unsupported.ToString(CultureInfo.InvariantCulture)), ("kinds", kinds));
                else h.T("sources.unsupported", ("n", r.Unsupported));
            }
            if (r.Failed > 0) { Dot(ref h); h.T("sources.failed_count", ("n", r.Failed)); }
            if (r.Skipped > 0) { Dot(ref h); h.T("sources.skipped_count", ("n", r.Skipped)); }
        }

        private static void Dot(ref Html h) => h.Text(" · ");
    }

    /// <summary>What stands under a source: why its last read ended without a result, the question before much is marked as missing, and its buttons.</summary>
    private sealed class More(SourceRow r, bool canRead, bool admin) : IComponent
    {
        public void Write(ref Html h)
        {
            if (r.State is "unreachable" or "empty" or "unreadable" or "failed") Notice.Warn("sources.problem." + r.State).Write(ref h);
            if (r.Truncated) Notice.Warn("sources.truncated").Write(ref h);
            if (r.State == "confirm") Notice.Warn(new Say("sources.confirm", ("n", r.PendingMissing.ToString(CultureInfo.InvariantCulture)))).Write(ref h);
            if (!canRead && !admin) return;
            h.Open(Tag.Div); h.Class("cluster"u8);
            if (canRead && r.State == "confirm") new PostButton($"/sources/{r.Id}/missing", "sources.confirm_yes") { Kind = ButtonKind.Outline, IconName = Ic.Check }.Write(ref h);
            if (canRead && r.State != "reading") new PostButton($"/sources/{r.Id}/read", "sources.read_now") { Kind = ButtonKind.Outline, IconName = Ic.Refresh }.Write(ref h);
            if (admin) new LinkButton($"/sources/{r.Id}/remove", "sources.remove", ButtonKind.QuietDanger) { IconName = Ic.Trash, Mini = true, Dialog = true }.Write(ref h);
            h.Close(Tag.Div);
        }
    }
}

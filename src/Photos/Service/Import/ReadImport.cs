using Base.Core;
using Base.Service;
using Photos.Library;

namespace Photos.Import;

/// <summary>
/// The caller's own move from Google: its state and numbers, the files that could not be read, and the folders that can be chosen (the folders of the last look at the sources root that no other person's sources or move use). Rows only, never
/// the drive. Another person's move is not seen.
/// </summary>
[Tool]
public sealed class ReadImport : Service<None, ImportView>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    /// <summary>SQL: the folders of the last look that the person $1 may choose.</summary>
    internal const string Choices = """
        select f from source_root r cross join unnest(r.folders) as f where r.id = 1
          and not exists (select 1 from sources s where s.folder = f and s.person <> $1)
          and not exists (select 1 from import_claims c where c.folder = f and c.person <> $1)
        """;

    /// <summary>SQL: a part of the move <c>i</c> waits or runs.</summary>
    internal const string Busy = "exists (select 1 from jobs j where j.kind = 'google' and j.state in ('waiting', 'running') and starts_with(j.key, replace(i.person::text, '-', '') || ':'))";

    protected override async ValueTask<Result<ImportView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var import = batch.Add($"""
            select case when i.state in ('running', 'waiting') and not {Busy} then 'failed' else i.state end, i.folder, i.problem, i.run_id, i.added, i.present, i.albums, i.unsupported, i.unsupported_kinds, i.without_json, i.failed
            from imports i where i.person = $1
            """, static r => (State: r.GetString(0), Folder: r.GetString(1), Problem: r.IsDBNull(2) ? null : r.GetString(2), Run: r.IsDBNull(3) ? (long?)null : r.GetInt64(3), Added: r.GetInt32(4), Present: r.GetInt32(5),
                Albums: r.GetInt32(6), Unsupported: r.GetInt32(7), Kinds: r.GetString(8), WithoutJson: r.GetInt32(9), Failed: r.GetInt32(10)), c.UserId);
        var names = batch.Add("""
            select name from (select distinct name from import_entries where person = $1 and kind = 'picture' and state = 'failed'
                union all select name from import_zips where person = $1 and state = 'broken') f order by name limit 30
            """, static r => r.GetString(0), c.UserId);
        var folders = batch.Add(Choices + " order by lower(f) limit 500", static r => r.GetString(0), c.UserId);
        // the look at the folders: its progress only for the person who asked for it
        var look = batch.Add("""
            select case when r.state = 'looking' and not exists (select 1 from jobs j where j.kind = 'folders' and j.state in ('waiting', 'running')) then 'unreachable' else r.state end,
                   (select j.id from job_runs j where j.id = r.run_id and j.actor = $1)
            from source_root r where r.id = 1
            """, static r => (State: r.GetString(0), Run: r.IsDBNull(1) ? (long?)null : r.GetInt64(1)), c.UserId.ToString());
        await batch.RunAsync(c.Ct);
        var i = import.Items.Count == 1 ? import.Items[0] : (State: "", Folder: (string?)null!, Problem: (string?)null, Run: (long?)null, Added: 0, Present: 0, Albums: 0, Unsupported: 0, Kinds: "", WithoutJson: 0, Failed: 0);
        var root = look.Items.Count == 1 ? look.Items[0] : (State: (string?)null!, Run: (long?)null);
        return new ImportView(i.State, i.Folder, i.Problem, i.Run, i.Added, i.Present, i.Albums, i.Unsupported, i.Kinds, i.WithoutJson, i.Failed, [.. names.Items], [.. folders.Items], root.State, root.Run);
    }
}

using Base.Core;
using Base.Service;
using Photos.Library;

namespace Photos.Sources;

/// <summary>What the page that adds a source offers: the folders of the last look and the people. Rows only, never the drive.</summary>
[NoTool("part of adding a source, which is an administrator's own step")]
public sealed class ReadSourceChoices : Service<None, SourceChoices>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Sources);

    protected override async ValueTask<Result<SourceChoices>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var root = batch.Add("select case when r.state = 'looking' and not exists (select 1 from jobs j where j.kind = 'folders' and j.state in ('waiting', 'running')) then 'unreachable' else r.state end, r.folders, r.run_id from source_root r where r.id = 1",
            static r => (State: r.GetString(0), Folders: r.GetFieldValue<string[]>(1), Run: r.IsDBNull(2) ? (long?)null : r.GetInt64(2)));
        var people = batch.Add("select id, name from users where state = 'active' order by name, id limit 200", static r => new LibraryChoice(r.GetGuid(0), r.GetString(1)));
        await batch.RunAsync(c.Ct);
        var row = root.Items.Count == 1 ? root.Items[0] : (State: (string?)null, Folders: Array.Empty<string>(), Run: (long?)null);
        return new SourceChoices(row.State, row.Folders, row.Run, [.. people.Items]);
    }
}

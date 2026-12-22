using Base.Core;
using Base.Service;
using Base.Web;
using Photos.Library;

namespace Photos.Sources;

/// <summary>An administrator asks which folders lie below the sources root: a job looks, the request itself never touches the drive.</summary>
[NoTool("part of adding a source, which is an administrator's own step")]
public sealed class LookForFolders(JobRuns runs, Jobs jobs) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Sources);

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        var busy = await c.Tx.QueryAsync("select 1 from source_root r where r.id = 1 and r.state = 'looking' and exists (select 1 from jobs j where j.kind = 'folders' and j.state in ('waiting', 'running'))", static r => true, c.Ct);
        if (busy.Count > 0) return new None();
        var run = await runs.StartAsync("photos.folders", "Fotos", [new(SourceFoldersHandler.Step)], null, c.UserId.ToString(), c.Ct);
        await c.Tx.ExecAsync("insert into source_root (id, state, run_id) values (1, 'looking', $1) on conflict (id) do update set state = 'looking', run_id = $1", c.Ct, run);
        await jobs.QueueAsync(c.Tx, SourceFoldersHandler.JobKind, "look", null, null, c.Ct);
        return new None();
    }
}

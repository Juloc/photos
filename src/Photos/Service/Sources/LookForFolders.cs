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
        await SourceWrites.LookAsync(c.Tx, c.UserId, runs, jobs, c.Ct);
        return new None();
    }
}

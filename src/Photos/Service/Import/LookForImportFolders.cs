using Base.Core;
using Base.Service;
using Base.Web;
using Photos.Library;
using Photos.Sources;

namespace Photos.Import;

/// <summary>A person looks which folders lie below the sources root, to choose the one with their export: a job looks, the request itself never touches the drive.</summary>
[NoTool("part of choosing a folder on the import page")]
public sealed class LookForImportFolders(JobRuns runs, Jobs jobs) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        await SourceWrites.LookAsync(c.Tx, c.UserId, runs, jobs, c.Ct);
        return new None();
    }
}

using Base.Core;
using Base.Service;
using Base.Web;
using Photos.Library;

namespace Photos.Sources;

/// <summary>An administrator takes a source away: its pictures leave the library, nothing on the drive is touched.</summary>
[NoTool("an administrator's own step")]
public sealed class RemoveSource(Jobs jobs) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Sources) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) => await SourceWrites.RemoveAsync(c.Tx, c.In, jobs, c.Ct) ? new None() : Error.NotFound();
}

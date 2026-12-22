using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Sources;

/// <summary>"Read now": starts a read of a source of the caller (an administrator: of any). False when one runs already.</summary>
[Tool]
public sealed class ScanSource(JobRuns runs, Jobs jobs) : Service<Guid, bool>
{
    public override ServiceInfo Info => new(Op.Write, Photos.Library.PhotoPermissions.Write);

    protected override ValueTask<Result<bool>> Run(Call<Guid> c) => SourceWrites.AskReadAsync(c.Tx, c.In, c.UserId, c.Caller.Role == Roles.Admin, approveMissing: false, runs, jobs, c.Ct);
}

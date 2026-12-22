using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Sources;

/// <summary>The person's yes to "more than half of this source was not found": reads the folder again and marks what is still not there, as long as it is not more than what was asked about.</summary>
[NoTool("a person's yes before much is marked as missing")]
public sealed class ConfirmMissing(JobRuns runs, Jobs jobs) : Service<Guid, bool>
{
    public override ServiceInfo Info => new(Op.Write, Photos.Library.PhotoPermissions.Write);

    protected override ValueTask<Result<bool>> Run(Call<Guid> c) => SourceWrites.AskReadAsync(c.Tx, c.In, c.UserId, c.Caller.Role == Roles.Admin, approveMissing: true, runs, jobs, c.Ct);
}

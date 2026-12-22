using Base.Accounts;
using Base.Core;
using Base.Service;
using Photos.Library;

namespace Photos.Sources;

/// <summary>May the caller follow this progress run: the run of a source they may see, of their own move from Google or look for folders, or, for an administrator, of any look for folders. Anything else is "not found".</summary>
[NoTool("the progress door calls it")]
public sealed class CheckSourceRun : Service<long, None>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    protected override async ValueTask<Result<None>> Run(Call<long> c)
    {
        var rows = await c.Sql.QueryAsync("""
            select 1 from sources where run_id = $1 and (person = $2 or $3::boolean)
            union all select 1 from source_root where run_id = $1 and $3::boolean
            union all select 1 from source_root r join job_runs j on j.id = r.run_id where r.run_id = $1 and j.actor = $4
            union all select 1 from imports where run_id = $1 and person = $2 limit 1
            """, static r => true, c.Ct, c.In, c.UserId, c.Caller.Role == Roles.Admin, c.UserId.ToString());
        return rows.Count > 0 ? new None() : Error.NotFound();
    }
}

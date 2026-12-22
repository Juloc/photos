using Base.Accounts;
using Base.Core;
using Base.Service;
using Photos.Library;

namespace Photos.Sources;

/// <summary>May the caller follow this progress run: the run of a source they may see or of the move from Google into their own library, or, for an administrator, of any move or look for folders. Anything else is "not found".</summary>
[NoTool("the progress door calls it")]
public sealed class CheckSourceRun : Service<long, None>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    protected override async ValueTask<Result<None>> Run(Call<long> c)
    {
        var rows = await c.Sql.QueryAsync("""
            select 1 from sources where run_id = $1 and (person = $2 or $3::boolean)
            union all select 1 from source_root where run_id = $1 and $3::boolean
            union all select 1 from imports where run_id = $1 and (person = $2 or $3::boolean) limit 1
            """, static r => true, c.Ct, c.In, c.UserId, c.Caller.Role == Roles.Admin);
        return rows.Count > 0 ? new None() : Error.NotFound();
    }
}

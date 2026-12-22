using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Photos.Sources;

/// <summary>The sources a person may see: those that fill their own library; an administrator sees all of them. Reads rows only, never the drive.</summary>
[Tool]
public sealed class ListSources : Service<None, IReadOnlyList<SourceRow>>
{
    public override ServiceInfo Info => new(Op.Read, Photos.Library.PhotoPermissions.Read);

    protected override async ValueTask<Result<IReadOnlyList<SourceRow>>> Run(Call<None> c) =>
        await c.Sql.QueryAsync($"""
            select s.id, s.folder, u.name, s.person = $1,
                   case when s.state = 'reading' and not {SourceWrites.Reading} then 'failed' else s.state end,
                   s.read_at, s.pictures, s.added, s.missing, s.unsupported, s.unsupported_kinds, s.failed, s.skipped, s.truncated, s.pending_missing, s.run_id
            from sources s join users u on u.id = s.person
            where s.person = $1 or $2::boolean
            order by lower(s.folder), u.name, s.id limit 200
            """, static r => new SourceRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
                r.GetInt32(6), r.GetInt32(7), r.GetInt32(8), r.GetInt32(9), r.GetString(10), r.GetInt32(11), r.GetInt32(12), r.GetBoolean(13), r.GetInt32(14), r.IsDBNull(15) ? null : r.GetInt64(15)),
            c.Ct, c.UserId, c.Caller.Role == Roles.Admin);
}

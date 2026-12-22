using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Photos.Library;

/// <summary>What waits for the storage drive: how many pictures, since when, and how the last try went (<c>ok</c>, <c>unreachable</c>, <c>not_there</c>, <c>unwritable</c>).</summary>
public sealed record InboxState(int Waiting, DateTimeOffset? Since, string Tree);

/// <summary>For "Bildquellen": the caller's own waiting pictures (an administrator: all of them) and the state of the originals tree. Rows only, never the drive.</summary>
[NoTool("part of the picture sources page")]
public sealed class ReadInbox : Service<None, InboxState>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    protected override async ValueTask<Result<InboxState>> Run(Call<None> c)
    {
        var rows = await c.Sql.QueryAsync("""
            select count(*)::int, min(a.inbox_since), coalesce((select state from originals_tree where id = 1), 'ok')
            from assets a where a.inbox_since is not null and ($2::boolean or exists (select 1 from library_items li where li.asset = a.id and li.person = $1))
            """, static r => new InboxState(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1), r.GetString(2)), c.Ct, c.UserId, c.Caller.Role == Roles.Admin);
        return rows[0];
    }
}

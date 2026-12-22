using Base.Accounts;
using Base.Core;
using Base.Service;
using Photos.Sources;

namespace Photos.Library;

/// <summary>
/// What "Bildquellen" says about the originals: how many pictures wait for the drive, since when and how the last try went (<c>ok</c>, <c>unreachable</c>, <c>not_there</c>, <c>unwritable</c>); where the tree was last found; the inbox copies
/// that are missing or damaged; how many pictures had to be moved again; and, for an administrator, the copies without a row and the people they can be given to.
/// </summary>
public sealed record InboxState(int Waiting, DateTimeOffset? Since, string Tree, string? Root, int Problems, DateTimeOffset? ProblemSince, IReadOnlyList<string> ProblemNames, int MovedAgain, int WithoutRow,
    IReadOnlyList<LibraryChoice> People);

/// <summary>For "Bildquellen": the caller's own waiting pictures and damaged copies (an administrator: all of them). Rows only, never the drive.</summary>
[NoTool("part of the picture sources page")]
public sealed class ReadInbox(TimeProvider clock) : Service<None, InboxState>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    private const string Mine = "($2::boolean or exists (select 1 from library_items li where li.asset = a.id and li.person = $1))";

    protected override async ValueTask<Result<InboxState>> Run(Call<None> c)
    {
        var admin = c.Caller.Role == Roles.Admin;
        var batch = c.Sql.Batch();
        var head = batch.Add($"""
            select (select count(*)::int from assets a where a.inbox_since is not null and {Mine}),
                   (select min(a.inbox_since) from assets a where a.inbox_since is not null and {Mine}),
                   coalesce((select state from originals_tree where id = 1), 'ok'),
                   (select root from originals_tree where id = 1),
                   (select count(*)::int from assets a where a.copy_problem_since is not null and {Mine}),
                   (select min(a.copy_problem_since) from assets a where a.copy_problem_since is not null and {Mine}),
                   (select count(distinct r.asset)::int from tree_rereads r where $2::boolean),
                   (select count(*)::int from inbox_orphans o where $2::boolean and not o.done and o.written <= $3)
            """, static r => (Waiting: r.GetInt32(0), Since: r.IsDBNull(1) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(1), Tree: r.GetString(2), Root: r.IsDBNull(3) ? null : r.GetString(3),
                Problems: r.GetInt32(4), ProblemSince: r.IsDBNull(5) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(5), Again: r.GetInt32(6), Orphans: r.GetInt32(7)),
            c.UserId, admin, clock.GetUtcNow() - InboxKeeper.OrphanReady);
        var names = batch.Add($"""
            select distinct on (a.id) coalesce(nullif(li.file_name, ''), replace(a.id::text, '-', '')) from assets a join library_items li on li.asset = a.id
            where a.copy_problem_since is not null and ($2::boolean or li.person = $1) order by a.id limit 20
            """, static r => r.GetString(0), c.UserId, admin);
        var people = batch.Add("select id, name from users where state = 'active' and $1::boolean order by name, id limit 200", static r => new LibraryChoice(r.GetGuid(0), r.GetString(1)), admin);
        await batch.RunAsync(c.Ct);
        var h = head.Items[0];
        return new InboxState(h.Waiting, h.Since, h.Tree, h.Root, h.Problems, h.ProblemSince, [.. names.Items], h.Again, h.Orphans, [.. people.Items]);
    }
}

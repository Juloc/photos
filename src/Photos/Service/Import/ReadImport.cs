using Base.Accounts;
using Base.Core;
using Base.Service;
using Photos.Library;
using Photos.Sources;

namespace Photos.Import;

/// <summary>
/// The moves from Google: a member sees the progress and numbers of the move into their own library, never a folder's name; an administrator sees all of them and what starting one needs. Rows only, never the drive.
/// </summary>
[Tool]
public sealed class ReadImport : Service<None, ImportView>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    /// <summary>SQL: a part of the move <c>i</c> waits or runs.</summary>
    internal const string Busy = "exists (select 1 from jobs j where j.kind = 'google' and j.state in ('waiting', 'running') and starts_with(j.key, replace(i.person::text, '-', '') || ':'))";

    protected override async ValueTask<Result<ImportView>> Run(Call<None> c)
    {
        var admin = c.Caller.Role == Roles.Admin;
        var batch = c.Sql.Batch();
        var imports = batch.Add($"""
            select i.person, u.name, case when i.state in ('running', 'waiting') and not {Busy} then 'failed' else i.state end, i.folder, i.problem, i.run_id, i.added, i.present, i.albums, i.unsupported, i.unsupported_kinds, i.without_json, i.failed
            from imports i join users u on u.id = i.person where i.person = $1 or $2::boolean order by (i.person = $1) desc, i.started desc limit 50
            """, r => new ImportRow(r.GetGuid(0), r.GetString(1), r.GetGuid(0) == c.UserId, r.GetString(2), admin ? r.GetString(3) : null, r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetInt64(5),
                r.GetInt32(6), r.GetInt32(7), r.GetInt32(8), r.GetInt32(9), r.GetString(10), r.GetInt32(11), r.GetInt32(12), []), c.UserId, admin);
        var names = batch.Add("""
            select name from (select distinct name from import_entries where person = $1 and kind = 'picture' and state = 'failed'
                union all select name from import_zips where person = $1 and state = 'broken') f order by name limit 30
            """, static r => r.GetString(0), c.UserId);
        var people = batch.Add("select id, name from users where state = 'active' and $1::boolean order by name, id limit 200", static r => new LibraryChoice(r.GetGuid(0), r.GetString(1)), admin);
        var root = batch.Add("""
            select case when r.state = 'looking' and not exists (select 1 from jobs j where j.kind = 'folders' and j.state in ('waiting', 'running')) then 'unreachable' else r.state end, r.folders, r.run_id
            from source_root r where r.id = 1 and $1::boolean
            """, static r => (State: r.GetString(0), Folders: r.GetFieldValue<string[]>(1), Run: r.IsDBNull(2) ? (long?)null : r.GetInt64(2)), admin);
        await batch.RunAsync(c.Ct);
        var look = root.Items.Count == 1 ? root.Items[0] : (State: (string?)null!, Folders: Array.Empty<string>(), Run: (long?)null);
        return new ImportView([.. imports.Items.Select(i => i.Mine ? i with { FailedNames = [.. names.Items] } : i)], admin, [.. people.Items], look.Folders, look.State, look.Run);
    }
}

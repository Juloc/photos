using Base.Core;
using Base.Service;
using Photos.Library;

namespace Photos.Sources;

/// <summary>An administrator makes a folder a source of a person's library. The folder must be one of the last look at the sources root: nobody types a path. Nothing is read yet.</summary>
[NoTool("an administrator says whose library a folder fills")]
public sealed class AddSource : Service<AddSourceInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Sources) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<Guid>> Run(Call<AddSourceInput> c)
    {
        var v = new Validator();
        if ((await c.Tx.QueryAsync("select 1 from source_root where id = 1 and $1 = any(folders)", static r => true, c.Ct, c.In.Folder ?? "")).Count == 0) v.Fail("folder", Validator.NotValid);
        if ((await c.Tx.QueryAsync("select 1 from users where id = $1 and state = 'active'", static r => true, c.Ct, c.In.Person)).Count == 0) v.Fail("person", Validator.NotValid);
        if (v.Error is { } wrong) return wrong;
        var id = Guid.CreateVersion7();
        if (await c.Tx.ExecAsync("insert into sources (id, person, folder) values ($1, $2, $3) on conflict (person, folder) do nothing", c.Ct, id, c.In.Person, c.In.Folder) == 0)
            return Error.Conflict("photos.source_exists", "This folder fills this library already.");
        return id;
    }
}

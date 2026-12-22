using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>
/// Queues the derived files of a photo the caller sees again (a door found its tile missing). Once per asset: a job that waits or runs adds nothing. Another person's photo is 404. A picture that lies only in a folder that is read in place is
/// left alone: a page view never touches the drive (decision 4); the next read a person asks for makes its small pictures again.
/// </summary>
[NoTool("the file doors call it")]
public sealed class QueueDerive(Jobs jobs) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Read);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var rows = await c.Tx.QueryAsync("select li.edit::text, a.path is not null or a.inbox_since is not null from visible_assets($1) v join library_items li on li.id = v.item_id join assets a on a.id = v.asset_id where v.asset_id = $2",
            static r => (Edit: r.IsDBNull(0) ? null : r.GetString(0), OwnCopy: r.GetBoolean(1)), c.Ct, c.UserId, c.In);
        if (rows.Count == 0) return Error.NotFound();
        if (!rows[0].OwnCopy) return new None();
        await jobs.QueueAsync(c.Tx, "derive", c.In.ToString(), rows[0].Edit is { } edit ? new { edit = System.Text.Json.JsonDocument.Parse(edit).RootElement.Clone() } : null, null, c.Ct);
        return new None();
    }
}

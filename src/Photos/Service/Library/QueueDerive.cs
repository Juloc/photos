using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>Queues the derived files of a photo the caller sees again (a door found its tile missing). Once per asset: a job that waits or runs adds nothing. Another person's photo is 404.</summary>
[NoTool("the file doors call it")]
public sealed class QueueDerive(Jobs jobs) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Read);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var rows = await c.Tx.QueryAsync("select li.edit::text from visible_assets($1) v join library_items li on li.id = v.item_id where v.asset_id = $2", static r => r.IsDBNull(0) ? null : r.GetString(0), c.Ct, c.UserId, c.In);
        if (rows.Count == 0) return Error.NotFound();
        await jobs.QueueAsync(c.Tx, "derive", c.In.ToString(), rows[0] is { } edit ? new { edit = System.Text.Json.JsonDocument.Parse(edit).RootElement.Clone() } : null, null, c.Ct);
        return new None();
    }
}

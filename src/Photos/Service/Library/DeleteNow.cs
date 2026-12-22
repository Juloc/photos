using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>Removes a photo that is in the caller's bin for good, now: the row goes, and the purge job (queued here) removes the asset and its files when no other library holds it. Only a photo in the bin; anything else is 404.</summary>
[NoTool("a delete for good is the person's own step")]
public sealed class DeleteNow(Jobs jobs) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (await c.Tx.ExecAsync("delete from library_items where person = $1 and asset = $2 and deleted_at is not null", c.Ct, c.UserId, c.In) != 1) return Error.NotFound();
        await jobs.QueueAsync(c.Tx, "purge", "now-" + Guid.CreateVersion7(), null, null, c.Ct);
        return new None();
    }
}

using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>
/// Removes a photo that is in the caller's bin for good, now: the row goes, and the purge job (queued here) removes the asset and its files when no other library holds it. A picture of a folder is only hidden (true): the file is never touched,
/// and the row stays so that a later read does not bring it back. Only a photo in the bin; anything else is 404.
/// </summary>
[NoTool("a delete for good is the person's own step")]
public sealed class DeleteNow(Jobs jobs, TimeProvider clock) : Service<Guid, bool>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<bool>> Run(Call<Guid> c)
    {
        if (await c.Tx.ExecAsync("update library_items li set hidden_at = $3 where li.person = $1 and li.asset = $2 and li.deleted_at is not null and li.hidden_at is null and " + PhotoWrites.InMyFolder, c.Ct, c.UserId, c.In, clock.GetUtcNow()) == 1) return true;
        if (await c.Tx.ExecAsync("delete from library_items where person = $1 and asset = $2 and deleted_at is not null and hidden_at is null", c.Ct, c.UserId, c.In) != 1) return Error.NotFound();
        await jobs.QueueAsync(c.Tx, "purge", "now-" + Guid.CreateVersion7(), null, null, c.Ct);
        return false;
    }
}

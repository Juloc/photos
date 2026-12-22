using Base.Core;
using Base.Service;

namespace Photos.Library;

/// <summary>Moves the caller's photo to the bin for 30 days (no question: the toast has Undo). The row stays; the purge removes it later, or only hides it when the picture is in a folder: the answer says which.</summary>
[NoTool("the person's own step")]
public sealed class MoveToBin(TimeProvider clock) : Service<Guid, bool>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<bool>> Run(Call<Guid> c)
    {
        var rows = await c.Tx.QueryAsync($"update library_items li set deleted_at = $3 where li.person = $1 and li.asset = $2 and li.deleted_at is null returning {PhotoWrites.InMyFolder}", static r => r.GetBoolean(0), c.Ct, c.UserId, c.In, clock.GetUtcNow());
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

/// <summary>Takes the caller's photo out of the bin, within 30 days.</summary>
[NoTool("the person's own step")]
public sealed class RestoreFromBin(TimeProvider clock) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await c.Tx.ExecAsync("update library_items set deleted_at = null where person = $1 and asset = $2 and deleted_at is not null and hidden_at is null and deleted_at > $3", c.Ct, c.UserId, c.In, clock.GetUtcNow() - Base.Data.Bin.Keep) == 1 ? new None() : Error.NotFound();
}

using Base.Core;
using Base.Service;

namespace Photos.Library;

/// <summary>Moves the caller's photo to the bin for 30 days (no question: the toast has Undo). The row stays; the purge removes it later.</summary>
[NoTool("the person's own step")]
public sealed class MoveToBin(TimeProvider clock) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await c.Tx.ExecAsync("update library_items set deleted_at = $3 where person = $1 and asset = $2 and deleted_at is null", c.Ct, c.UserId, c.In, clock.GetUtcNow()) == 1 ? new None() : Error.NotFound();
}

/// <summary>Takes the caller's photo out of the bin, within 30 days.</summary>
[NoTool("the person's own step")]
public sealed class RestoreFromBin(TimeProvider clock) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await c.Tx.ExecAsync("update library_items set deleted_at = null where person = $1 and asset = $2 and deleted_at is not null and deleted_at > $3", c.Ct, c.UserId, c.In, clock.GetUtcNow() - Base.Data.Bin.Keep) == 1 ? new None() : Error.NotFound();
}

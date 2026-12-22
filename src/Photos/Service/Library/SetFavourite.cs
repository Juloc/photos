using Base.Core;
using Base.Service;

namespace Photos.Library;

/// <param name="Asset">The photo.</param><param name="On">The favourite mark to set.</param>
public sealed record FavouriteInput(Guid Asset, bool On);

/// <summary>Sets or clears the favourite mark of the caller's own live photo; one that is not theirs or is in the bin is 404.</summary>
[NoTool("the person's own mark")]
public sealed class SetFavourite : Service<FavouriteInput, None>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<None>> Run(Call<FavouriteInput> c) =>
        await c.Tx.ExecAsync("update library_items set favourite = $3 where person = $1 and asset = $2 and deleted_at is null", c.Ct, c.UserId, c.In.Asset, c.In.On) == 1 ? new None() : Error.NotFound();
}

using Base.Core;
using Base.Service;

namespace Photos.Library;

/// <summary>The caller's photos in the bin, the ones that went in last first (at most 200; the bin empties itself after 30 days).</summary>
[NoTool("the person's own bin")]
public sealed class ReadBin : Service<None, IReadOnlyList<BinRow>>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    protected override async ValueTask<Result<IReadOnlyList<BinRow>>> Run(Call<None> c) =>
        await c.Sql.QueryAsync($"""
            select li.asset, li.deleted_at, a.derived_at is not null, {PhotoWrites.InMyFolder} from library_items li join assets a on a.id = li.asset
            where li.person = $1 and li.deleted_at is not null and li.hidden_at is null order by li.deleted_at desc limit 200
            """, static r => new BinRow(r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1), r.GetBoolean(2), r.GetBoolean(3)), c.Ct, c.UserId);
}

using Base.Core;
using Base.Service;

namespace Photos.Library;

/// <summary>
/// The room of the inbox for so many bytes (the setting <c>photos.inbox_gb</c>, and never so much that less than 5 GB stays free on the data disk), making some when too little is left: the caller then deletes the copies the answer names.
/// </summary>
[NoTool("the upload door calls it")]
public sealed class MakeInboxRoom(InboxKeeper keeper) : Service<long, InboxKeeper.Room>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<InboxKeeper.Room>> Run(Call<long> c)
    {
        var stored = await c.Tx.QueryAsync("select value::text from instance_settings where key = $1", static r => r.GetString(0), c.Ct, PhotoLimits.InboxGbKey);
        return await keeper.MakeRoomAsync(c.Tx, c.In, PhotoLimits.InboxBytes(stored.FirstOrDefault()), c.Ct);
    }
}

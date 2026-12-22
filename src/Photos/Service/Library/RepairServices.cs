using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>A person asks for the small pictures that are gone to be made again: their own pictures (an administrator: everybody's). False when that runs already.</summary>
[NoTool("a person presses for it; it can wake a sleeping drive")]
public sealed class RebuildPictures(Jobs jobs) : Service<None, bool>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<bool>> Run(Call<None> c)
    {
        Guid? person = c.Caller.Role == Roles.Admin ? null : c.UserId;
        var start = PictureRebuild.KeyStart(person);
        if ((await c.Tx.QueryAsync("select 1 from jobs where kind = 'rebuild' and state in ('waiting', 'running') and starts_with(key, $1)", static r => true, c.Ct, start)).Count > 0) return false;
        await jobs.QueueAsync(c.Tx, PictureRebuild.JobKind, start + "0", new RebuildJob(person, Guid.Empty, 0), null, c.Ct);
        return true;
    }
}

/// <summary>An administrator gives the copies of the inbox that no row knows to a person's library. False when that runs already.</summary>
[NoTool("an administrator says whose library lost pictures go into")]
public sealed class TakeBackCopies(Jobs jobs) : Service<Guid, bool>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Sources);

    protected override async ValueTask<Result<bool>> Run(Call<Guid> c)
    {
        var v = new Validator();
        if ((await c.Tx.QueryAsync("select 1 from users where id = $1 and state = 'active'", static r => true, c.Ct, c.In)).Count == 0) v.Fail("person", Validator.NotValid);
        if (v.Error is { } wrong) return wrong;
        if ((await c.Tx.QueryAsync("select 1 from jobs where kind = 'recover' and state in ('waiting', 'running')", static r => true, c.Ct)).Count > 0) return false;
        await jobs.QueueAsync(c.Tx, InboxRecovery.JobKind, $"{c.In:N}:0", new RecoverJob(c.In, Guid.Empty, 0), null, c.Ct);
        return true;
    }
}

using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Photos.Library;

/// <param name="MaxBytes">The largest picture (the setting <c>photos.max_mb</c>).</param>
/// <param name="Room">How many bytes the inbox still takes (the setting <c>photos.inbox_gb</c>, and never so much that less than 5 GB stays free on the data disk).</param>
public sealed record UploadLimits(long MaxBytes, long Room);

/// <summary>What the upload door asks before it reads a byte of a file.</summary>
[NoTool("an installation setting, not for an AI")]
public sealed class ReadUploadLimit(Inbox inbox) : Service<None, UploadLimits>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Write);

    protected override async ValueTask<Result<UploadLimits>> Run(Call<None> c)
    {
        var rows = await c.Sql.QueryAsync("""
            select (select value::text from instance_settings where key = $1), (select value::text from instance_settings where key = $2),
                   (select coalesce(sum(bytes), 0)::bigint from assets where inbox_since is not null)
            """, static r => (Max: r.IsDBNull(0) ? null : r.GetString(0), Inbox: r.IsDBNull(1) ? null : r.GetString(1), Waiting: r.GetInt64(2)), c.Ct, PhotoLimits.MaxMbKey, PhotoLimits.InboxGbKey);
        return new UploadLimits(PhotoLimits.MaxBytes(rows[0].Max), inbox.Room(rows[0].Waiting, PhotoLimits.InboxBytes(rows[0].Inbox)));
    }
}

using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Photos.Library;

/// <summary>The largest upload in bytes, from the setting <c>photos.max_mb</c> (default 200): the door asks before it reads a byte of a file.</summary>
[NoTool("an installation setting, not for an AI")]
public sealed class ReadUploadLimit : Service<None, long>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Write);

    protected override async ValueTask<Result<long>> Run(Call<None> c)
    {
        var stored = await c.Sql.QueryAsync("select value::text from instance_settings where key = $1", static r => r.GetString(0), c.Ct, PhotoLimits.MaxMbKey);
        return PhotoLimits.MaxBytes(stored.FirstOrDefault());
    }
}

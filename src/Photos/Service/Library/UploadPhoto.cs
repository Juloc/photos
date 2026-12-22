using Base.Core;
using Base.Service;
using Base.Web;

namespace Photos.Library;

/// <summary>Stores a checked draft for the caller (the door made the draft). The same bytes twice are one asset and two rows for two people; the person's own second upload adds nothing new.</summary>
[NoTool("the browser's upload door calls it with a file; an AI has no file to give")]
public sealed class UploadPhoto(OriginalsRoot root, Jobs jobs, Zones zones, TimeProvider clock) : Service<PhotoDraft, UploadedPhoto>
{
    public override ServiceInfo Info => new(Op.Write, PhotoPermissions.Write);

    protected override async ValueTask<Result<UploadedPhoto>> Run(Call<PhotoDraft> c) =>
        await PhotoWrites.SaveAsync(c.Tx, c.UserId, c.In, zones.For(c.Caller), root, jobs, clock, c.Ct);
}

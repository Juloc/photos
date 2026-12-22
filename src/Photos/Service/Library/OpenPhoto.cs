using Base.Core;
using Base.Service;

namespace Photos.Library;

/// <summary>What a file door asks first: may the caller see this asset (<c>visible_assets</c>), and where are its bytes. A photo of another person that no album shows them, one in the bin and one that is not there are the same 404.</summary>
[NoTool("the file doors call it")]
public sealed class OpenPhoto : Service<Guid, OpenedPhoto>
{
    public override ServiceInfo Info => new(Op.Read, PhotoPermissions.Read);

    protected override async ValueTask<Result<OpenedPhoto>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var photo = batch.Add(PhotoAccess.Sql, PhotoAccess.Row, c.UserId, c.In);
        var places = batch.Add(PhotoAccess.PlacesSql, PhotoAccess.Place, c.UserId, c.In);
        await batch.RunAsync(c.Ct);
        return photo.Items.Count == 1 ? photo.Items[0] with { Places = [.. places.Items] } : Error.NotFound();
    }
}

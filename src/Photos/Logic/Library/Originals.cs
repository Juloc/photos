using Photos.Sources;

namespace Photos.Library;

/// <summary>
/// An original that is open to read, or why there is none: <see cref="Unreachable"/> says the drive did not answer (else the file is gone); <see cref="Moved"/> says it left the inbox for the tree since the picture was looked up, so look it up
/// again.
/// </summary>
public sealed record Original(Stream? Content, long Length, bool Unreachable, bool Moved = false);

/// <summary>
/// Opens the original of a picture the caller has already let the person see: from the inbox while a copy is there, else from the originals tree through its gate, or for a picture of a folder through the sources' gate from a source of its owner and
/// only while the file is still what was read then.
/// </summary>
public static class Originals
{
    public static async Task<Original> OpenAsync(OpenedPhoto photo, Inbox inbox, OriginalsTree tree, SourceAccess access, CancellationToken ct)
    {
        // while there is a copy on the data disk it is read from there, so the drive can sleep on
        if (photo.InInbox || photo.Kept)
        {
            if (inbox.Open(photo.Asset, photo.MediaType) is { } copy) return new(copy, copy.Length, false);
            if (photo.InInbox) return new(null, 0, false, Moved: true);
        }
        if (photo.Path is { } path) return await tree.OpenAsync(path, photo.TreeMarker, ct);
        var unreachable = false;
        foreach (var place in photo.Places)
        {
            OpenedSource opened;
            try { opened = await access.OpenAsync(place.Folder, place.Path, ct); }
            catch (SourceUnreachableException) { opened = new(OpenState.Unreachable); }
            if (opened.State == OpenState.Ok && opened.Bytes == place.Bytes && opened.Modified == place.Modified) return new(access.Read(opened.File!, opened.Bytes), opened.Bytes, false);
            if (opened.File is not null) await access.CloseAsync(opened.File);       // another file under the old name
            unreachable |= opened.State == OpenState.Unreachable;
        }
        return new(null, 0, unreachable);
    }
}

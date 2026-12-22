using Photos.Sources;

namespace Photos.Library;

/// <summary>An original that is open to read, or why there is none: <see cref="Unreachable"/> says the drive did not answer (else the file is gone).</summary>
public sealed record Original(Stream? Content, long Length, bool Unreachable);

/// <summary>
/// Opens the original of a picture the caller has already let the person see: from the originals tree, or for a picture of a folder through the gate from a source of its owner and only while the file is still what was read then.
/// </summary>
public static class Originals
{
    public static async Task<Original> OpenAsync(OpenedPhoto photo, OriginalsRoot root, SourceAccess access, CancellationToken ct)
    {
        if (photo.Path is { } path)
        {
            var full = OriginalPaths.Resolve(root.Path, path);
            if (full is null || !File.Exists(full)) return new(null, 0, false);
            var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            return new(file, file.Length, false);
        }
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

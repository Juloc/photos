using System.Security.Cryptography;
using Base.Core;
using Base.Web;
using Base.Web.Files;
using Base.Web.Images;

namespace Photos.Library;

/// <summary>
/// Takes the bytes of one upload: the first bytes decide the type (FILE-02: png, jpeg, gif, webp, never SVG or anything else), the body streams into a temporary file in <c>.tmp</c> of the inbox while its SHA-256 is counted, and the
/// size is held to the limit as it streams. The facts are read from the finished file; a file that is no picture is refused and removed.
/// </summary>
public static class PhotoIntake
{
    public static async Task<Result<PhotoDraft>> TakeAsync(Stream body, Inbox inbox, string fileName, long maxBytes, CancellationToken ct)
    {
        var head = new byte[FileKinds.HeadBytes];
        var have = 0;
        while (have < head.Length)
        {
            var n = await body.ReadAsync(head.AsMemory(have), ct);
            if (n == 0) break;
            have += n;
        }
        if (have == 0) return PhotoErrors.Of(PhotoErrors.Empty);
        var type = FileKinds.Sniff(head.AsSpan(0, have));
        if (!FileKinds.IsImage(type)) return PhotoErrors.Of(PhotoErrors.NotAPicture);       // before a byte is kept

        inbox.Ensure();
        var tmp = Path.Combine(inbox.TmpDir, Guid.NewGuid().ToString("N") + ".upload");
        var keep = false;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                async Task Put(ReadOnlyMemory<byte> piece)
                {
                    total += piece.Length;
                    if (total > maxBytes) throw new PhotoTooLargeException();
                    hash.AppendData(piece.Span);
                    await file.WriteAsync(piece, ct);
                }
                await Put(head.AsMemory(0, have));
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await body.ReadAsync(buffer, ct)) > 0) await Put(buffer.AsMemory(0, read));
                file.Flush(flushToDisk: true);       // the picture is said to be stored only when it is on the disk
            }
            var facts = ImageFacts.Read(tmp);
            if (facts.Width is not { } w || facts.Height is not { } h) return PhotoErrors.Of(PhotoErrors.Unreadable);
            var camera = Camera(facts.Make, facts.Model);
            keep = true;
            return new PhotoDraft(tmp, hash.GetHashAndReset(), total, type, w, h, facts.Orientation, facts.TakenLocal, facts.Offset, facts.Latitude, facts.Longitude, camera, facts.Lens, FileNames.Clean(fileName));
        }
        catch (PhotoTooLargeException) { return PhotoErrors.Of(PhotoErrors.TooLarge); }
        finally { if (!keep && File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>"Make Model" without saying the make twice (many models start with it).</summary>
    public static string? Camera(string? make, string? model)
    {
        make = make?.Trim(); model = model?.Trim();
        if (string.IsNullOrEmpty(model)) return string.IsNullOrEmpty(make) ? null : make;
        if (string.IsNullOrEmpty(make) || model.StartsWith(make, StringComparison.OrdinalIgnoreCase)) return model;
        return make + " " + model;
    }

    private sealed class PhotoTooLargeException : Exception;
}

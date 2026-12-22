using System.Globalization;

namespace Photos.Library;

/// <summary>
/// Where an original lies in the readable tree (ARCHITECTURE "Originals on disk"): <c>yyyy/mm/yyyy-mm-dd_hh-mm-ss_&lt;first 8 hex of sha256&gt;.&lt;ext&gt;</c> by the day taken (the camera's clock), <c>undated/&lt;8 hex&gt;.&lt;ext&gt;</c> when
/// there is no day. The extension comes from the type the first bytes said, never from the name the person sent. Pure: no disk is touched here except by <see cref="Free"/>.
/// </summary>
public static class OriginalPaths
{
    /// <summary>The extension of a type the library takes (the four of FILE-02); anything else is a mistake of the caller.</summary>
    public static string Extension(string mediaType) => mediaType switch
    {
        "image/jpeg" => "jpg",
        "image/png" => "png",
        "image/gif" => "gif",
        "image/webp" => "webp",
        _ => throw new ArgumentException("Not a picture type of the library: " + mediaType, nameof(mediaType)),
    };

    /// <summary>A day that a camera can mean: a clock that was never set shows year 0 or 1970; only years from 1900 to 2100 count as a day taken.</summary>
    public static bool IsDay(DateTime? taken) => taken is { Year: >= 1900 and <= 2100 };

    /// <summary>The path below the root, with forward slashes, for a picture of this day (or none) and hash.</summary>
    public static string Relative(DateTime? takenLocal, ReadOnlySpan<byte> sha256, string mediaType)
    {
        if (sha256.Length < 4) throw new ArgumentException("A hash has 32 bytes.", nameof(sha256));
        var hex = Convert.ToHexString(sha256[..4]).ToLowerInvariant();
        var ext = Extension(mediaType);
        if (takenLocal is not { } t || !IsDay(t)) return $"undated/{hex}.{ext}";
        var inv = CultureInfo.InvariantCulture;
        return string.Create(inv, $"{t.Year:0000}/{t.Month:00}/{t.Year:0000}-{t.Month:00}-{t.Day:00}_{t.Hour:00}-{t.Minute:00}-{t.Second:00}_{hex}.{ext}");
    }

    /// <summary>
    /// The full path of a relative one inside <paramref name="root"/>, or null when it would leave the root (an absolute path, a <c>..</c> segment, a back slash, an empty segment, the temporary folder). Nothing that comes out of this lies outside
    /// the root, whatever the row said (SEC-03: a path of the database is trusted no further than a path of a request).
    /// </summary>
    public static string? Resolve(string root, string? relative)
    {
        if (string.IsNullOrEmpty(relative) || relative.Length > 300 || relative.Contains('\\') || relative.Contains('\0') || Path.IsPathRooted(relative)) return null;
        var parts = relative.Split('/');
        if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.StartsWith('.'))) return null;
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(fullRoot, relative));
        return full.StartsWith(fullRoot, StringComparison.Ordinal) ? full : null;
    }

    /// <summary>
    /// The relative path to write to: <paramref name="relative"/> itself, or the same with <c>_2</c>, <c>_3</c> ... before the extension when a file of another size already lies there (two pictures with one second and the same first hash
    /// bytes; in practice never). A file of the same size is the same picture (an earlier write that never got its row) and is kept as it is.
    /// </summary>
    public static string Free(string root, string relative, long bytes)
    {
        var candidate = relative;
        for (var n = 2; n < 100; n++)
        {
            var full = Resolve(root, candidate) ?? throw new ArgumentException("The path leaves the root.", nameof(relative));
            if (!File.Exists(full) || new FileInfo(full).Length == bytes) return candidate;
            var dot = relative.LastIndexOf('.');
            candidate = $"{relative[..dot]}_{n}{relative[dot..]}";
        }
        throw new IOException("No free name for the original.");
    }
}

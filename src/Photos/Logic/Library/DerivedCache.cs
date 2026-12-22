using System.Security.Cryptography;
using System.Text;
using Base.Web.Images;

namespace Photos.Library;

/// <summary>
/// The derived files (ARCHITECTURE "Derived files"): the tile (256 px) and the viewer copy (1600 px) as WebP in <c>BASE_DATA/cache/&lt;2 hex&gt;/&lt;sha256&gt;-&lt;side&gt;.webp</c>, with <c>-&lt;8 hex of the edit&gt;</c> before the extension when the photo has a stored edit.
/// Rebuildable, so never backed up; a missing file is queued again by the door that asked for it.
/// </summary>
public sealed class DerivedCache(string root)
{
    public const int Tile = 256, View = 1600;

    public static readonly int[] Sides = [Tile, View];

    public string Root { get; } = Path.GetFullPath(root);

    /// <summary>The key of an edit in a file name: empty for none, else the first 8 hex digits of the hash of its JSON.</summary>
    public static string EditKey(string? editJson) =>
        string.IsNullOrWhiteSpace(editJson) ? "" : "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(editJson)))[..8].ToLowerInvariant();

    public string PathOf(ReadOnlySpan<byte> sha256, int side, string? editJson = null)
    {
        if (side is not (Tile or View)) throw new ArgumentOutOfRangeException(nameof(side));
        var hex = Convert.ToHexString(sha256).ToLowerInvariant();
        return Path.Combine(Root, hex[..2], $"{hex}-{side}{EditKey(editJson)}.webp");
    }

    public bool Exists(ReadOnlySpan<byte> sha256, int side, string? editJson = null) => File.Exists(PathOf(sha256, side, editJson));

    public FileStream? Open(ReadOnlySpan<byte> sha256, int side, string? editJson = null)
    {
        try { return new FileStream(PathOf(sha256, side, editJson), FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    /// <summary>Makes both derived files from a picture file (of the data folder). Null when they are made, else why the picture could not be decoded.</summary>
    public async Task<ImageRefusal?> MakeAsync(ReadOnlyMemory<byte> sha256, string path, string? editJson, ImageEdit? edit, CancellationToken ct)
    {
        try
        {
            var made = await ImageDerivatives.WebpAsync(path, Sides, edit, null, ct);
            foreach (var (side, bytes) in made) await WriteAsync(sha256, side, editJson, bytes, ct);
            return null;
        }
        catch (ImageRefusedException refused) { return refused.Reason; }
    }

    /// <summary>Writes a derived file so that a reader never sees half of it: a temporary file beside it, then a move.</summary>
    public async Task WriteAsync(ReadOnlyMemory<byte> sha256, int side, string? editJson, byte[] webp, CancellationToken ct)
    {
        var path = PathOf(sha256.Span, side, editJson);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(tmp, webp, ct);
            File.Move(tmp, path, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>Removes every derived file of a picture, whatever its edit (the purge): the folder of its first two hex digits is searched for its hash.</summary>
    public void RemoveAll(ReadOnlySpan<byte> sha256)
    {
        var hex = Convert.ToHexString(sha256).ToLowerInvariant();
        var dir = Path.Combine(Root, hex[..2]);
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, hex + "-*.webp")) File.Delete(file);
    }
}

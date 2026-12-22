using System.Security.Cryptography;
using System.Text;
using Photos.Sources;

namespace Photos.Library;

/// <summary>The gate of the originals tree: an instance of its own, so a hung sources drive never stops the tree and the other way round. Longer than the sources' limit: a sleeping drive needs a while to spin up, and a flush of a large file takes time.</summary>
public sealed record TreeGate(SourceGate Gate)
{
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(20);
}

/// <summary>The copy in the inbox is not what its row says; the picture stays where it is and is tried again later.</summary>
public sealed class InboxDamagedException() : Exception("The inbox copy does not have the size and hash of its picture.");

/// <summary>The tree did not take a file as it should (the copy differs).</summary>
public sealed class TreeWriteException(string message) : IOException(message);

/// <summary>
/// The one way the originals tree is reached (decisions 4 and 11), every access through the gate. Which folder is the tree is said by a marker file of ours, written once: a folder without it (a drive that is not mounted) is "not there" and is
/// never filled. Nothing is written but a new file under a name of ours, our own temporary files and the marker; nothing is deleted but those temporary files and what the purge said.
/// </summary>
public sealed class OriginalsTree(ITreeFs fs, TreeGate gate, OriginalsRoot places)
{
    public const string MarkerName = ".photos-tree";
    private const string MarkerStart = "photos ";
    private const int Piece = 256 * 1024;

    private SourceGate Gate => gate.Gate;

    /// <summary>
    /// The folder that is the tree: with a marker the database knows, the one that holds it. Without one (never marked): a folder that holds a file the database knows (an installation of before the marker), or, when it knows none, the mount when
    /// there is one, else the data folder. Null when the tree is not there.
    /// </summary>
    public async Task<string?> LocateAsync(string? marker, IReadOnlyList<(string Path, long Bytes)> known, CancellationToken ct)
    {
        if (marker is not null)
        {
            foreach (var root in places.Candidates)
                if (await MarkerAsync(root, ct) == marker) return root;
            return null;
        }
        if (known.Count > 0)
        {
            foreach (var root in places.Candidates)
                foreach (var (path, bytes) in known)
                    if (OriginalPaths.Resolve(root, path) is { } full && await Gate.RunAsync(() => fs.FileLength(full), ct) == bytes) return root;
            return null;
        }
        return await Gate.RunAsync(() => fs.FolderExists(places.MountPath), ct) ? places.MountPath : places.Fallback;
    }

    /// <summary>The marker of a folder that was found by <see cref="LocateAsync"/> without one: its own when it has one already, else a new one, written and flushed.</summary>
    public async Task<string> MarkAsync(string root, CancellationToken ct)
    {
        if (await MarkerAsync(root, ct) is { } there) return there;
        var marker = MarkerStart + Guid.NewGuid().ToString("N");
        var bytes = Encoding.ASCII.GetBytes(marker);
        // written apart and then named, so a marker is never half there
        var tmpFolder = Path.Combine(root, ".tmp");
        var tmp = Path.Combine(tmpFolder, Guid.NewGuid().ToString("N") + ".part");
        var writer = await Gate.RunAsync(() => { fs.CreateFolder(tmpFolder); return fs.CreateNew(tmp); }, ct);
        try { await Gate.RunAsync(() => { writer.Write(bytes, bytes.Length); writer.Flush(); return true; }, ct); }
        finally { await Gate.CloseAsync(writer); }
        await Gate.RunAsync(() => { fs.Rename(tmp, Path.Combine(root, MarkerName)); fs.FlushFolder(root); return true; }, ct);
        return marker;
    }

    private async Task<string?> MarkerAsync(string root, CancellationToken ct)
    {
        var path = Path.Combine(root, MarkerName);
        var text = await Gate.RunAsync(() =>
        {
            if (fs.FileLength(path) is not (> 0 and <= 100)) return null;
            using var file = fs.OpenRead(path);
            var buffer = new byte[100];
            return Encoding.ASCII.GetString(buffer, 0, file.Read(buffer, buffer.Length));
        }, ct);
        return text is not null && text.StartsWith(MarkerStart, StringComparison.Ordinal) ? text : null;
    }

    /// <summary>
    /// Puts a picture into the tree and returns its relative path. A file that is there under the wanted name with the same size and hash is the same picture (an earlier move that was cut off) and is kept; another one is never touched, the name
    /// gets <c>_2</c>. The copy goes into a temporary file, is flushed, read back and compared, and only then gets its name.
    /// </summary>
    public async Task<string> PutAsync(string root, Func<Stream> inbox, string wanted, long bytes, byte[] sha256, CancellationToken ct)
    {
        var relative = wanted;
        string full;
        for (var n = 2; ; n++)
        {
            full = OriginalPaths.Resolve(root, relative) ?? throw new ArgumentException("The path leaves the root.", nameof(wanted));
            var there = await Gate.RunAsync(() => fs.FileLength(full), ct);
            if (there is null) break;
            if (there == bytes && (await HashAsync(full, ct)).SequenceEqual(sha256)) return relative;
            if (n >= 100) throw new TreeWriteException("No free name for the original.");
            var dot = wanted.LastIndexOf('.');
            relative = $"{wanted[..dot]}_{n}{wanted[dot..]}";
        }

        var tmpFolder = Path.Combine(root, ".tmp");
        var tmp = Path.Combine(tmpFolder, Guid.NewGuid().ToString("N") + ".part");
        var named = false;
        try
        {
            var writer = await Gate.RunAsync(() => { fs.CreateFolder(tmpFolder); return fs.CreateNew(tmp); }, ct);
            try
            {
                using var read = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total = 0;
                await using (var from = inbox())
                {
                    while (true)
                    {
                        // a buffer for each piece: a write that hangs and comes back later must not read one that is in use again
                        var piece = new byte[Piece];
                        var n = await from.ReadAtLeastAsync(piece, piece.Length, throwOnEndOfStream: false, ct);
                        if (n == 0) break;
                        read.AppendData(piece, 0, n);
                        total += n;
                        await Gate.RunAsync(() => { writer.Write(piece, n); return true; }, ct);
                    }
                }
                if (total != bytes || !read.GetHashAndReset().AsSpan().SequenceEqual(sha256)) throw new InboxDamagedException();
                await Gate.RunAsync(() => { writer.Flush(); return true; }, ct);
            }
            finally { await Gate.CloseAsync(writer); }

            if (await Gate.RunAsync(() => fs.FileLength(tmp), ct) != bytes || !(await HashAsync(tmp, ct)).SequenceEqual(sha256)) throw new TreeWriteException("The copy in the tree differs from the picture.");
            var folder = Path.GetDirectoryName(full)!;
            await Gate.RunAsync(() =>
            {
                fs.CreateFolder(folder);
                fs.Rename(tmp, full);
                // the name and every folder that may be new
                for (var up = folder; up is not null && up.Length >= root.Length; up = Path.GetDirectoryName(up)) fs.FlushFolder(up);
                return true;
            }, ct);
            named = true;
            if (await Gate.RunAsync(() => fs.FileLength(full), ct) != bytes) throw new TreeWriteException("The file is not there under its name.");
            return relative;
        }
        finally
        {
            if (!named) await QuietlyAsync(tmp, ct);
        }
    }

    private async Task QuietlyAsync(string tmp, CancellationToken ct)
    {
        try { await Gate.RunAsync(() => { if (fs.FileLength(tmp) is not null) fs.Delete(tmp); return true; }, ct); }
        catch (Exception e) when (e is SourceUnreachableException or IOException or UnauthorizedAccessException) { /* the next move removes what is left */ }
    }

    private async Task<byte[]> HashAsync(string path, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var file = await Gate.RunAsync(() => fs.OpenRead(path), ct);
        try
        {
            while (true)
            {
                var (piece, n) = await Gate.RunAsync(() => { var own = new byte[Piece]; return (own, file.Read(own, own.Length)); }, ct);
                if (n == 0) return hash.GetHashAndReset();
                hash.AppendData(piece, 0, n);
            }
        }
        finally { await Gate.CloseAsync(file); }
    }

    /// <summary>
    /// A read of a file that was moved earlier: null when it gives back the picture, else <c>missing</c> or <c>differs</c> (also a file that cannot be read although the tree can). A drive that does not answer throws; that says nothing about
    /// the file.
    /// </summary>
    public async Task<string?> CheckAsync(string root, string relative, long bytes, byte[] sha256, CancellationToken ct)
    {
        var full = OriginalPaths.Resolve(root, relative);
        if (full is null || await Gate.RunAsync(() => fs.FileLength(full), ct) is not { } there) return "missing";
        if (there != bytes) return "differs";
        try { return (await HashAsync(full, ct)).SequenceEqual(sha256) ? null : "differs"; }
        catch (IOException)
        {
            // one broken file must not hold up every other check for good; when the marker cannot be read either, it is the drive
            if (await MarkerAsync(root, ct) is null) throw;
            return "differs";
        }
    }

    /// <summary>Removes the temporary files of moves that were cut off (only names of ours).</summary>
    public async Task CleanAsync(string root, CancellationToken ct)
    {
        var folder = Path.Combine(root, ".tmp");
        var names = await Gate.RunAsync(() => fs.Files(folder), ct);
        foreach (var name in names.Where(n => n.EndsWith(".part", StringComparison.Ordinal) && Guid.TryParseExact(n[..^5], "N", out _)))
            await Gate.RunAsync(() => { fs.Delete(Path.Combine(folder, name)); return true; }, ct);
    }

    /// <summary>Deletes a file the purge removed from the library: only one of that size (another file under the name is not ours to delete). Gone already is fine.</summary>
    public async Task DeleteAsync(string root, string relative, long bytes, CancellationToken ct)
    {
        if (OriginalPaths.Resolve(root, relative) is not { } full) return;
        await Gate.RunAsync(() =>
        {
            if (fs.FileLength(full) == bytes) { fs.Delete(full); fs.FlushFolder(Path.GetDirectoryName(full)!); }
            return true;
        }, ct);
    }

    /// <summary>Opens an original to read; every piece goes through the gate. When no folder has it: unreachable when the tree is not there (its marker is nowhere), else the file is gone.</summary>
    public async Task<Original> OpenAsync(string relative, string? marker, CancellationToken ct)
    {
        try
        {
            foreach (var root in places.Candidates)
            {
                if (OriginalPaths.Resolve(root, relative) is not { } full) return new(null, 0, false);
                var file = await Gate.RunAsync(() => fs.FileLength(full) is null ? null : fs.OpenRead(full), ct);
                if (file is null) continue;
                var bytes = await Gate.RunAsync(() => file.Bytes, ct);
                return new(new GatedStream(Gate, file, bytes), bytes, false);
            }
            if (marker is not null)
            {
                foreach (var root in places.Candidates)
                    if (await MarkerAsync(root, ct) == marker) return new(null, 0, false);
                return new(null, 0, true);
            }
            return new(null, 0, false);
        }
        catch (Exception e) when (e is SourceUnreachableException or IOException or UnauthorizedAccessException) { return new(null, 0, true); }
    }
}

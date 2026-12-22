namespace Photos.Library;

/// <summary>How much room a disk has. A test puts its own in (a full disk).</summary>
public interface IDiskSpace
{
    long Free(string folder);
}

public sealed class DiskSpace : IDiskSpace
{
    public long Free(string folder) => new DriveInfo(folder).AvailableFreeSpace;
}

/// <summary>
/// The inbox of the data folder (decision 11): a new picture lies here as <c>inbox/&lt;asset id&gt;.&lt;ext&gt;</c> until a job has put it into the originals tree and a later read of the tree has passed (<see cref="InboxKeeper"/>). The name is the asset's id, not its hash, so that removing one asset can never
/// take the copy of another one of the same bytes. New bytes come in through <c>.tmp</c> inside it (the same disk, so the last step is an atomic rename).
/// </summary>
public sealed class Inbox(string dataFolder, IDiskSpace disk)
{
    /// <summary>The room that is always left free on the data disk, whatever the limit of the inbox is.</summary>
    public const long KeepFree = 5L * 1024 * 1024 * 1024;

    private readonly string _data = Path.GetFullPath(dataFolder);

    public string Folder => Path.Combine(_data, "inbox");
    public string TmpDir => Path.Combine(Folder, ".tmp");

    public void Ensure()
    {
        if (Directory.Exists(TmpDir)) return;
        Directory.CreateDirectory(TmpDir);
        // the new folders stay also after a power cut
        DurableFiles.FlushFolder(Folder);
        DurableFiles.FlushFolder(_data);
    }

    public string PathOf(Guid asset, string mediaType) => Path.Combine(Folder, $"{asset:N}.{OriginalPaths.Extension(mediaType)}");

    /// <summary>The free bytes of the data disk.</summary>
    public long FreeOnDisk()
    {
        Ensure();
        return disk.Free(Folder);
    }

    /// <summary>The copy of this asset whatever its type, or null.</summary>
    public string? Find(Guid asset) => Directory.Exists(Folder) ? Directory.EnumerateFiles(Folder, $"{asset:N}.*").FirstOrDefault() : null;

    /// <summary>Gives a finished temporary file its name in the inbox, so that it stays also after a power cut.</summary>
    public void Take(string tmp, Guid asset, string mediaType)
    {
        Ensure();
        File.Move(tmp, PathOf(asset, mediaType), overwrite: true);
        DurableFiles.FlushFolder(Folder);
    }

    public FileStream? Open(Guid asset, string mediaType)
    {
        try { return new FileStream(PathOf(asset, mediaType), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, useAsync: true); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    public void Delete(Guid asset, string mediaType)
    {
        var path = PathOf(asset, mediaType);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>The pictures that lie in the folder itself, by their asset id.</summary>
    public IEnumerable<(Guid Asset, string Path)> Copies()
    {
        if (!Directory.Exists(Folder)) yield break;
        foreach (var path in Directory.EnumerateFiles(Folder))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) yield return (id, path);
    }

    /// <summary>Removes temporary files that nothing has written to for a day (of an upload or a derivation that was cut off).</summary>
    public void CleanTmp(DateTimeOffset now)
    {
        if (!Directory.Exists(TmpDir)) return;
        foreach (var path in Directory.EnumerateFiles(TmpDir))
            if (File.GetLastWriteTimeUtc(path) < now.UtcDateTime.AddDays(-1)) File.Delete(path);
    }
}

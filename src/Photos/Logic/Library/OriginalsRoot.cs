namespace Photos.Library;

/// <summary>
/// The folder of the originals (decision 1): <c>/originals</c> when that folder exists and can be written (a storage drive is mounted there), else <c>BASE_DATA/originals</c>. The folder <c>.tmp</c> inside it takes an upload
/// while it is hashed; it lies on the same file system as the tree, so the last step is an atomic move.
/// </summary>
public sealed class OriginalsRoot(string path)
{
    public const string Mount = "/originals";

    public string Path { get; } = System.IO.Path.GetFullPath(path);
    public string TmpDir => System.IO.Path.Combine(Path, ".tmp");

    /// <summary>The folder to use: <paramref name="mount"/> if it exists and a file can be made in it, else <c>originals</c> inside <paramref name="dataFolder"/>.</summary>
    public static OriginalsRoot Resolve(string dataFolder, string mount = Mount) =>
        new(Writable(mount) ? mount : System.IO.Path.Combine(dataFolder, "originals"));

    private static bool Writable(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return false;
            var probe = System.IO.Path.Combine(folder, ".write-" + Guid.NewGuid().ToString("N"));
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Makes the folders (the root and <c>.tmp</c>) when they are not there.</summary>
    public void Ensure() => Directory.CreateDirectory(TmpDir);
}

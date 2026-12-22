namespace Photos.Library;

/// <summary>
/// On which kind of disk a path lies, as the system's list of mounts says it (<c>/proc/self/mountinfo</c>): read from that list alone, the path itself is never touched, so a sleeping drive sleeps on. A test puts its own list in.
/// </summary>
public sealed class MountTable(Func<string?> read)
{
    private static readonly string[] NetworkTypes = ["nfs", "nfs4", "cifs", "smb3", "smbfs", "9p", "virtiofs", "ceph", "glusterfs", "lustre", "afs", "ncpfs", "davfs", "autofs",
        "fuse.sshfs", "fuse.rclone", "fuse.glusterfs", "fuse.davfs2", "fuse.s3fs"];

    /// <summary>The list of this process's mounts, or null where there is none.</summary>
    public static string? ReadSystem()
    {
        try { return File.ReadAllText("/proc/self/mountinfo"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The type of the file system that holds <paramref name="path"/> and whether it is a network one; null when the list does not say.</summary>
    public (bool Network, string Type)? KindOf(string path)
    {
        if (read() is not { } list) return null;
        string? type = null;
        var longest = -1;
        foreach (var line in list.Split('\n'))
        {
            var parts = line.Split(' ');
            var dash = Array.IndexOf(parts, "-");
            if (parts.Length < 5 || dash < 0 || dash + 1 >= parts.Length) continue;
            // a blank in a mount point is written as \040
            var point = parts[4].Replace("\\040", " ", StringComparison.Ordinal);
            var under = point == "/" || path == point || path.StartsWith(point + "/", StringComparison.Ordinal);
            // the longest mount point holds the path; of two on one point the later one is on top
            if (under && point.Length >= longest) (longest, type) = (point.Length, parts[dash + 1]);
        }
        return type is null ? null : (NetworkTypes.Contains(type), type);
    }
}

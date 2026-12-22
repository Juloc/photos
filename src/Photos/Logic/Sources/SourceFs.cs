using Microsoft.Win32.SafeHandles;

namespace Photos.Sources;

public enum EntryKind { File, Folder, Link, Other }

/// <summary>One entry of a folder, as it is itself (a symbolic link is a link, never what it points at). <see cref="Modified"/> is the last write time in ticks, UTC.</summary>
public readonly record struct SourceEntry(string Name, EntryKind Kind, long Bytes, long Modified);

/// <summary>A file of the drive, opened to read.</summary>
public interface ISourceFile : IDisposable
{
    long Bytes { get; }
    long Modified { get; }

    /// <summary>Where the open file really is (every link followed), or null when the system cannot say.</summary>
    string? RealPath { get; }

    int Read(byte[] buffer, int count);

    /// <summary>Reads at a place of the file, whatever was read before.</summary>
    int ReadAt(byte[] buffer, int count, long position);
}

/// <summary>
/// What the app may do below the sources root: list, look and read. There is no way here to write, rename or delete. Every call blocks and may hang for ever on a drive that is gone, so it is only ever made inside <see cref="SourceGate"/>.
/// A test puts its own in (a drive that hangs, a count of the accesses).
/// </summary>
public interface ISourceFs
{
    /// <summary>The entries of a folder. The list is read as it is walked: walk it inside the gate.</summary>
    IEnumerable<SourceEntry> List(string folder);

    /// <summary>What lies at this path itself, without following a link; null when nothing does.</summary>
    EntryKind? Kind(string path);

    /// <summary>The folder with every link on its way followed.</summary>
    string RealFolder(string folder);

    ISourceFile OpenRead(string path);
}

/// <summary>The drive as .NET reads it: read access only.</summary>
public sealed class DiskSourceFs : ISourceFs
{
    private static readonly EnumerationOptions All = new() { AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false, RecurseSubdirectories = false };

    public IEnumerable<SourceEntry> List(string folder)
    {
        foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", All))
        {
            if (IsLink(info)) yield return new SourceEntry(info.Name, EntryKind.Link, 0, 0);
            else if (info is DirectoryInfo) yield return new SourceEntry(info.Name, EntryKind.Folder, 0, 0);
            else if (info is FileInfo { Exists: true } file) yield return new SourceEntry(info.Name, EntryKind.File, file.Length, file.LastWriteTimeUtc.Ticks);
            else yield return new SourceEntry(info.Name, EntryKind.Other, 0, 0);       // gone since it was listed
        }
    }

    public EntryKind? Kind(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget is not null) return EntryKind.Link;
        if (Directory.Exists(path)) return EntryKind.Folder;
        return File.Exists(path) ? EntryKind.File : null;
    }

    public string RealFolder(string folder)
    {
        var full = Path.GetFullPath(folder);
        var current = Path.GetPathRoot(full)!;
        foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = new DirectoryInfo(Path.Join(current, part));
            current = next.LinkTarget is null ? next.FullName : next.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
        }
        return current;
    }

    public ISourceFile OpenRead(string path) => new DiskFile(File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));

    private static bool IsLink(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null;

    private sealed class DiskFile(SafeFileHandle handle) : ISourceFile
    {
        private long _at;

        public long Bytes => RandomAccess.GetLength(handle);
        public long Modified => File.GetLastWriteTimeUtc(handle).Ticks;
        public string? RealPath => OperatingSystem.IsLinux() ? new FileInfo("/proc/self/fd/" + handle.DangerousGetHandle().ToString(System.Globalization.CultureInfo.InvariantCulture)).LinkTarget : null;

        public int Read(byte[] buffer, int count)
        {
            var n = RandomAccess.Read(handle, buffer.AsSpan(0, count), _at);
            _at += n;
            return n;
        }

        public int ReadAt(byte[] buffer, int count, long position) => RandomAccess.Read(handle, buffer.AsSpan(0, count), position);

        public void Dispose() => handle.Dispose();
    }
}

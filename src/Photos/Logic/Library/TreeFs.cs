using Microsoft.Win32.SafeHandles;
using Photos.Sources;

namespace Photos.Library;

/// <summary>A new file of the tree that is being written.</summary>
public interface ITreeWriter : IDisposable
{
    void Write(byte[] buffer, int count);

    /// <summary>Everything written is on the disk when this returns.</summary>
    void Flush();
}

/// <summary>
/// What the app may do in the originals tree: look, read, make a new file (never over another), give it its name (never over another), delete, flush. Every call blocks and may hang for ever on a drive that is gone, so it is only ever made
/// inside the gate (<see cref="OriginalsTree"/> is the only caller). A test puts its own in (a drive that hangs, is full, or loses its power).
/// </summary>
public interface ITreeFs
{
    bool FolderExists(string folder);

    /// <summary>The size of the file at this path, or null when there is none.</summary>
    long? FileLength(string path);

    /// <summary>The names of the files directly in a folder; empty when the folder is not there.</summary>
    IReadOnlyList<string> Files(string folder);

    ISourceFile OpenRead(string path);
    ITreeWriter CreateNew(string path);
    void CreateFolder(string folder);
    void Rename(string from, string to);
    void Delete(string path);
    void FlushFolder(string folder);
}

/// <summary>The tree as .NET reaches it.</summary>
public sealed class DiskTreeFs : ITreeFs
{
    private readonly DiskSourceFs _read = new();

    public bool FolderExists(string folder) => Directory.Exists(folder);

    public long? FileLength(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? file.Length : null;
    }

    public IReadOnlyList<string> Files(string folder) =>
        Directory.Exists(folder) ? [.. new DirectoryInfo(folder).EnumerateFiles().Select(f => f.Name)] : [];

    public ISourceFile OpenRead(string path)
    {
        // a file that is read back to be checked should come from the disk or the server, not from this machine's cache
        using (var handle = File.OpenHandle(path)) DurableFiles.DropCache(handle);
        return _read.OpenRead(path);
    }

    public ITreeWriter CreateNew(string path) => new Writer(File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));

    public void CreateFolder(string folder) => Directory.CreateDirectory(folder);

    public void Rename(string from, string to) => File.Move(from, to, overwrite: false);

    public void Delete(string path) => File.Delete(path);

    public void FlushFolder(string folder) => DurableFiles.FlushFolder(folder);

    private sealed class Writer(SafeFileHandle handle) : ITreeWriter
    {
        private long _at;

        public void Write(byte[] buffer, int count)
        {
            RandomAccess.Write(handle, buffer.AsSpan(0, count), _at);
            _at += count;
        }

        public void Flush()
        {
            RandomAccess.FlushToDisk(handle);
            DurableFiles.DropCache(handle);       // what is read back to be checked comes from the disk
        }

        public void Dispose() => handle.Dispose();
    }
}

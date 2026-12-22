using Microsoft.Extensions.DependencyInjection;
using Photos.Library;
using Photos.Sources;

namespace Photos.Tests;

/// <summary>The power went: every later access of the tree fails too, as nothing runs any more.</summary>
internal sealed class PowerCutException() : Exception("The power went.");

/// <summary>The disk of the originals tree as a test wants it: it counts, hangs, is full, or loses its power right after a step.</summary>
internal sealed class SpyTreeFs : ITreeFs
{
    private readonly DiskTreeFs _disk = new();
    private readonly ManualResetEventSlim _go = new(initialState: true);
    private int _calls;
    private volatile bool _cut;

    public int Calls => Volatile.Read(ref _calls);

    public bool Hang
    {
        set { if (value) _go.Reset(); else _go.Set(); }
    }

    /// <summary>Writing fails as on a full disk.</summary>
    public bool Full { get; set; }

    /// <summary>The step after which the power goes: <c>create</c>, <c>write</c>, <c>flush</c>, <c>rename</c> or <c>flushfolder</c>. Null: it stays.</summary>
    public string? CutAt
    {
        get => _cutAt;
        set { _cutAt = value; _cut = false; }
    }
    private string? _cutAt;

    public void Cut() => _cut = true;

    private void Seen()
    {
        Interlocked.Increment(ref _calls);
        _go.Wait();
        if (_cut) throw new PowerCutException();
    }

    private void After(string step)
    {
        if (_cutAt != step) return;
        _cut = true;
        throw new PowerCutException();
    }

    public bool FolderExists(string folder) { Seen(); return _disk.FolderExists(folder); }
    public long? FileLength(string path) { Seen(); return _disk.FileLength(path); }
    public IReadOnlyList<string> Files(string folder) { Seen(); return _disk.Files(folder); }
    public ISourceFile OpenRead(string path) { Seen(); return _disk.OpenRead(path); }
    public ITreeWriter CreateNew(string path) { Seen(); var writer = new Writer(this, _disk.CreateNew(path)); try { After("create"); } catch { writer.Dispose(); throw; } return writer; }
    public void CreateFolder(string folder) { Seen(); _disk.CreateFolder(folder); }
    public void Rename(string from, string to) { Seen(); _disk.Rename(from, to); After("rename"); }
    public void Delete(string path) { Seen(); _disk.Delete(path); }
    public void FlushFolder(string folder) { Seen(); _disk.FlushFolder(folder); After("flushfolder"); }

    private sealed class Writer(SpyTreeFs fs, ITreeWriter inner) : ITreeWriter
    {
        public void Write(byte[] buffer, int count)
        {
            fs.Seen();
            if (fs.Full) throw new IOException("No space left on device");
            inner.Write(buffer, count);
            fs.After("write");
        }

        public void Flush() { fs.Seen(); inner.Flush(); fs.After("flush"); }
        public void Dispose() => inner.Dispose();
    }
}

/// <summary>The room left on the data disk; plenty until a test says otherwise.</summary>
internal sealed class FakeDisk : IDiskSpace
{
    public long Left { get; set; } = 1L << 42;
    public long Free(string folder) => Left;
}

/// <summary>What the tests of the tree, the inbox and the purge do with the app of a <see cref="SourceKit"/>.</summary>
internal sealed partial class SourceKit
{
    public InboxMover Mover => Kit.App.Services.GetRequiredService<InboxMover>();
    public Inbox Inbox => Kit.App.Services.GetRequiredService<Inbox>();

    /// <summary>The folder that is the tree in these tests (no mount).</summary>
    public string TreeRoot => Path.Combine(Kit.DataDir, "originals");

    public Task SettleAsync() => Kit.SettleAsync();

    /// <summary>The nightly purge as it runs this long from now, and the work it leaves.</summary>
    public async Task PurgeAsync(TimeSpan later)
    {
        var services = Kit.App.Services;
        await PhotoWrites.PurgeAsync(Db, Inbox, services.GetRequiredService<DerivedCache>(), services.GetRequiredService<Base.Web.Jobs>(), DateTimeOffset.UtcNow + later, default);
        await SettleAsync();
    }

    /// <summary>The files of the originals tree that are pictures (not the temporary folder, not the marker).</summary>
    public string[] TreeFiles() => Directory.Exists(TreeRoot)
        ? [.. Directory.GetFiles(TreeRoot, "*", SearchOption.AllDirectories).Where(f => !Path.GetRelativePath(TreeRoot, f).Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.')))]
        : [];

    public string[] InboxFiles() => Directory.Exists(Inbox.Folder) ? Directory.GetFiles(Inbox.Folder) : [];

    /// <summary>The copies that are kept since a move are this much older.</summary>
    public Task AgeCopiesAsync(string by) => Db.ExecuteAsync($"update assets set kept_since = kept_since - interval '{by}', checked_at = checked_at - interval '{by}' where kept_since is not null");

    /// <summary>Four days later: the tree is read again and the copies go.</summary>
    public async Task SecondReadsAsync()
    {
        await AgeCopiesAsync("4 days");
        await Mover.PassAsync(default);
    }
}

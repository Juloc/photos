namespace Photos.Sources;

public enum OpenState { Ok, Missing, Unreachable }

/// <summary>An opened file of a source, or why there is none.</summary>
public sealed record OpenedSource(OpenState State, ISourceFile? File = null, long Bytes = 0, long Modified = 0) : IDisposable
{
    public void Dispose() => File?.Dispose();
}

/// <summary>
/// The one way a file of a source is opened, for the read job and for the download of an original: the path comes from the database (or from the walk), every step of it must be a real folder and the end a real file (no symbolic link anywhere),
/// the handle is read only, and the file that was opened must really lie where the path says (SEC-03).
/// </summary>
public sealed class SourceAccess(SourceRoot root, ISourceFs fs, SourceGate gate)
{
    public Task<OpenedSource> OpenAsync(string folder, string relative, CancellationToken ct) => gate.RunAsync(() => Open(folder, relative), ct);

    /// <summary>Closes an opened file through the gate (at once, or when a hung access comes back).</summary>
    public ValueTask CloseAsync(ISourceFile file) => gate.CloseAsync(file);

    /// <summary>A stream over an opened file whose every piece is read through the gate; it closes the file.</summary>
    public Stream Read(ISourceFile file, long bytes) => new GatedStream(gate, file, bytes);

    /// <summary>Whether the source folder answers and holds something: an empty one is a drive that is not there.</summary>
    public Task<bool> AnswersAsync(string folder, CancellationToken ct) => gate.RunAsync(() =>
    {
        try { return Holds(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }, ct);

    private bool Holds(string folder)
    {
        if (!SourcePaths.IsName(folder)) return false;
        var source = Path.Join(root.Path, folder);
        return fs.Kind(source) == EntryKind.Folder && fs.List(source).Any();
    }

    private OpenedSource Open(string folder, string relative)
    {
        try
        {
            if (!Holds(folder)) return new(OpenState.Unreachable);
            if (!SourcePaths.IsRelative(relative)) return new(OpenState.Missing);
            var parts = relative.Split('/');
            var current = Path.Join(root.Path, folder);
            for (var i = 0; i < parts.Length; i++)
            {
                current = Path.Join(current, parts[i]);
                if (fs.Kind(current) != (i == parts.Length - 1 ? EntryKind.File : EntryKind.Folder)) return new(OpenState.Missing);
            }
            var file = fs.OpenRead(current);
            try
            {
                // what was checked a moment ago may have been changed for a link meanwhile: ask the open file where it is
                if (file.RealPath is { } real && real != Path.Join(fs.RealFolder(root.Path), folder, relative)) { file.Dispose(); return new(OpenState.Missing); }
                return new(OpenState.Ok, file, file.Bytes, file.Modified);
            }
            catch { file.Dispose(); throw; }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return new(OpenState.Missing); }
        catch (IOException) { return new(OpenState.Unreachable); }
    }
}

namespace Photos.Sources;

/// <summary>The look at the sources root: which first-level folders are there. Only these can become a source; no path is ever typed by a person.</summary>
public sealed class SourceFolders(SourceRoot root, ISourceFs fs, SourceGate gate)
{
    public const int Most = 500;

    public async Task<(string State, string[] Folders)> LookAsync(CancellationToken ct)
    {
        try
        {
            if (await gate.RunAsync(() => fs.Kind(root.Path), ct) is null) return ("unreachable", []);
            var (entries, _) = await SourceListing.AllAsync(gate, fs, root.Path, SourcePaths.MaxFolders, ct);
            var folders = entries.Where(e => e.Kind == EntryKind.Folder && SourcePaths.IsName(e.Name) && !SourcePaths.IsPassedOver(e.Name))
                .Select(e => e.Name).Order(StringComparer.OrdinalIgnoreCase).Take(Most).ToArray();
            return (folders.Length == 0 ? "empty" : "ok", folders);
        }
        catch (SourceUnreachableException) { return ("unreachable", []); }
        catch (UnauthorizedAccessException) { return ("unreadable", []); }
        catch (IOException) { return ("unreachable", []); }
    }
}

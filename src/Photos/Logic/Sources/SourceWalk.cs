namespace Photos.Sources;

/// <summary>A picture file the walk found: its path below the source, its size and its last write time (ticks, UTC).</summary>
public readonly record struct FoundFile(string Path, long Bytes, long Modified);

/// <summary>What a walk saw. <see cref="Fault"/> is the state the read ends with (null: the walk is good); <see cref="Unlisted"/> are the places it could not see into, <see cref="Truncated"/> that it stopped at the limit of files or folders.</summary>
public sealed class WalkResult
{
    public string? Fault { get; init; }
    public List<FoundFile> Files { get; } = [];
    public Dictionary<string, int> Unsupported { get; } = [];
    public List<string> Unlisted { get; } = [];
    public int Skipped { get; set; }
    public bool Truncated { get; set; }
}

/// <summary>
/// Walks a source folder, through the gate: no symbolic link is followed, hidden files and the storage system's own folders are passed over, and the depth, the number of files and folders and the length of names have limits.
/// A root or a source folder that is empty, cannot be read or does not answer ends the walk with that state: nothing is then known about what is missing.
/// </summary>
public sealed class SourceWalk(SourceRoot root, ISourceFs fs, SourceGate gate)
{
    public async Task<WalkResult> WalkAsync(string folder, CancellationToken ct)
    {
        try
        {
            if (!SourcePaths.IsName(folder) || await gate.RunAsync(() => fs.Kind(root.Path), ct) is null) return new() { Fault = "unreachable" };
            if ((await SourceListing.AllAsync(gate, fs, root.Path, 1, ct)).Entries.Count == 0) return new() { Fault = "empty" };
            var source = Path.Join(root.Path, folder);
            var kind = await gate.RunAsync(() => fs.Kind(source), ct);
            if (kind is null) return new() { Fault = "unreachable" };
            if (kind != EntryKind.Folder) return new() { Fault = "unreadable" };

            var result = new WalkResult();
            var folders = 0;
            var open = new Queue<(string Path, int Depth)>();
            open.Enqueue(("", 0));
            while (open.Count > 0 && !result.Truncated)
            {
                var (relative, depth) = open.Dequeue();
                List<SourceEntry> entries;
                try
                {
                    var full = relative.Length == 0 ? source : Path.Join(source, relative);
                    // a folder that was swapped for a link after its parent was listed is not entered
                    if (relative.Length > 0 && await gate.RunAsync(() => fs.Kind(full), ct) != EntryKind.Folder) { result.Unlisted.Add(relative); continue; }
                    (entries, var cut) = await SourceListing.AllAsync(gate, fs, full, SourcePaths.MaxFiles, ct);
                    if (cut) result.Truncated = true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (relative.Length == 0) return new() { Fault = e is UnauthorizedAccessException ? "unreadable" : "unreachable" };
                    result.Unlisted.Add(relative);
                    continue;
                }
                if (relative.Length == 0 && entries.Count == 0) return new() { Fault = "empty" };
                foreach (var entry in entries)
                {
                    if (SourcePaths.IsPassedOver(entry.Name)) continue;
                    var path = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                    if (!SourcePaths.IsName(entry.Name) || path.Length > SourcePaths.MaxRelative) { result.Skipped++; continue; }
                    if (entry.Kind == EntryKind.Folder)
                    {
                        if (depth >= SourcePaths.MaxDepth - 1) { result.Skipped++; result.Unlisted.Add(path); }
                        else if (++folders > SourcePaths.MaxFolders) result.Truncated = true;
                        else open.Enqueue((path, depth + 1));
                    }
                    else if (entry.Kind != EntryKind.File) result.Skipped++;                 // a link or a special file is never opened
                    else if (entry.Bytes <= 0) { result.Skipped++; result.Unlisted.Add(path); }   // nothing in it yet (being written, or no real file): what was there before is not missing
                    else if (!SourcePaths.IsPictureName(entry.Name))
                    {
                        var ending = SourcePaths.Ending(entry.Name);
                        result.Unsupported[ending] = result.Unsupported.GetValueOrDefault(ending) + 1;
                    }
                    else if (result.Files.Count >= SourcePaths.MaxFiles) result.Truncated = true;
                    else result.Files.Add(new FoundFile(path, entry.Bytes, entry.Modified));
                }
            }
            if (result.Files.Count == 0 && result.Unsupported.Count == 0) return new() { Fault = result.Unlisted.Count > 0 ? "unreadable" : "empty" };
            return result;
        }
        catch (SourceUnreachableException) { return new() { Fault = "unreachable" }; }
        catch (UnauthorizedAccessException) { return new() { Fault = "unreadable" }; }
        catch (IOException) { return new() { Fault = "unreachable" }; }
    }
}

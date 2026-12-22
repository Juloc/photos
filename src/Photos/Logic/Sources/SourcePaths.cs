namespace Photos.Sources;

/// <summary>The folder below which the folders that can be read in place are mounted (<c>/sources</c>, read only). Nothing here touches the drive.</summary>
public sealed class SourceRoot(string path)
{
    public const string Mount = "/sources";

    public string Path { get; } = System.IO.Path.GetFullPath(path);
}

/// <summary>The rules of names and paths below the sources root, and the limits of a walk. Pure: nothing here touches a disk.</summary>
public static class SourcePaths
{
    /// <summary>The deepest folder below a source that is walked, the most files and folders of one walk, the longest name and the longest path below the source.</summary>
    public const int MaxDepth = 16, MaxFiles = 100_000, MaxFolders = 20_000, MaxName = 200, MaxRelative = 1000;

    // what a storage system keeps beside the pictures: its own small copies, its bins and its snapshots
    private static readonly HashSet<string> OfStorage = new(StringComparer.OrdinalIgnoreCase)
    {
        "@eaDir", "@Recycle", "@Recently-Snapshot", "#recycle", "#snapshot", "$RECYCLE.BIN", "System Volume Information", "lost+found",
    };

    /// <summary>One segment of a path: no separator, no <c>..</c>, no control character, not longer than <see cref="MaxName"/>.</summary>
    public static bool IsName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= MaxName && name is not ("." or "..") && !name.Contains('/') && !name.Any(char.IsControl);

    /// <summary>A name that is passed over: hidden (a leading dot) or a folder of the storage system itself.</summary>
    public static bool IsPassedOver(string name) => name.StartsWith('.') || OfStorage.Contains(name);

    /// <summary>A path below a source, as the database keeps it: names joined by <c>/</c>, never leaving the source.</summary>
    public static bool IsRelative(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaxRelative) return false;
        var parts = path.Split('/');
        return parts.Length <= MaxDepth + 1 && parts.All(IsName);
    }

    /// <summary>The types a folder is read for, by the ending of a file's name; its first bytes decide in the end.</summary>
    public static bool IsPictureName(string name) => Ending(name) is "jpg" or "jpeg" or "png" or "gif" or "webp";

    /// <summary>The ending of a name in small letters, for the count of what is not supported yet; empty when it has none that reads as one.</summary>
    public static string Ending(string name)
    {
        var dot = name.LastIndexOf('.');
        if (dot < 0 || name.Length - dot is < 2 or > 9) return "";
        var ending = name[(dot + 1)..].ToLowerInvariant();
        return ending.All(char.IsAsciiLetterOrDigit) ? ending : "";
    }
}

/// <summary>The count of kinds that are not supported yet, as the rows keep it ("heic:120,mp4:40").</summary>
public static class SourceKinds
{
    /// <summary>"120 HEIC, 40 MP4".</summary>
    public static string Words(string kinds) =>
        string.Join(", ", kinds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(k => k.Split(':')).Where(k => k.Length == 2 && k[0].Length > 0).Select(k => k[1] + " " + k[0].ToUpperInvariant()));
}

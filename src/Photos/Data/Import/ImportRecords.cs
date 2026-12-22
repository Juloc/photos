namespace Photos.Import;

/// <summary>The payload of one part of a move from Google: whose, which run (an older one does nothing) and which part.</summary>
public sealed record ImportJob(Guid Person, int Generation, int Part);

/// <param name="Folder">A folder below the sources root that holds the zip files of the export, one of <c>folders</c> of <c>read_import</c>.</param>
/// <param name="Person">Whose library the pictures go into, one of <c>people</c> of <c>read_import</c>.</param>
public sealed record StartImportInput(string Folder, Guid Person);

/// <summary>What a picture of the export adds to the person's row: the day and place of its JSON, the description as caption and the favourite mark.</summary>
public sealed record ImportFacts(DateTime? Taken, double? Latitude, double? Longitude, string Caption, bool Favourite);

/// <summary>
/// One person's move from Google: whose, its state (<c>running</c>, <c>waiting</c>, <c>done</c>, <c>failed</c>), why it waits or failed, and its numbers: pictures that are new, that were there already, albums, pictures of a kind that is not supported
/// yet (by ending), pictures without a JSON, and what failed. The folder is told only to an administrator, the names of failed files only to the person whose library it is.
/// </summary>
public sealed record ImportRow(Guid Person, string Name, bool Mine, string State, string? Folder, string? Problem, long? Run, int Added, int Present, int Albums, int Unsupported, string UnsupportedKinds, int WithoutJson, int Failed,
    IReadOnlyList<string> FailedNames);

/// <summary>
/// The moves the caller may see (their own; an administrator: all), and, for an administrator only, what starting one needs: the people, the folders of the last look (null state: none looked yet) and the look that goes on.
/// </summary>
public sealed record ImportView(IReadOnlyList<ImportRow> Imports, bool CanStart, IReadOnlyList<Photos.Sources.LibraryChoice> People, IReadOnlyList<string> Folders, string? FoldersState, long? LookRun);

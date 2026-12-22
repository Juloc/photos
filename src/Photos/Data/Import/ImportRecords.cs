namespace Photos.Import;

/// <summary>The payload of one part of a move from Google: whose, which run (an older one does nothing) and which part.</summary>
public sealed record ImportJob(Guid Person, int Generation, int Part);

/// <param name="Folder">A folder below the sources root that holds the zip files of the export, one of the choices of <c>read_import</c>.</param>
public sealed record StartImportInput(string Folder);

/// <summary>What a picture of the export adds to the person's row: the day and place of its JSON, the description as caption and the favourite mark.</summary>
public sealed record ImportFacts(DateTime? Taken, double? Latitude, double? Longitude, string Caption, bool Favourite);

/// <summary>
/// The move from Google as the person sees it: the folder, its state (<c>running</c>, <c>waiting</c>, <c>done</c>, <c>failed</c>; empty when there was none), why it waits or failed, and its numbers: pictures that are new, that were there
/// already, albums, pictures of a kind that is not supported yet (by ending), pictures without a JSON, and what failed. <see cref="Folders"/> are the folders that can be chosen (null state of the list: none looked yet).
/// </summary>
public sealed record ImportView(string State, string? Folder, string? Problem, long? Run, int Added, int Present, int Albums, int Unsupported, string UnsupportedKinds, int WithoutJson, int Failed,
    IReadOnlyList<string> FailedNames, IReadOnlyList<string> Folders, string? FoldersState, long? LookRun);

namespace Photos.Sources;

/// <summary>
/// One source as a person sees it: the folder, whose library it fills, its state (<c>new</c>, <c>reading</c>, <c>ok</c>, <c>confirm</c>, <c>unreachable</c>, <c>empty</c>, <c>unreadable</c>, <c>failed</c>), when the last read came to an end and
/// its counts. <see cref="Run"/> is the progress run of a read that goes on.
/// </summary>
public sealed record SourceRow(Guid Id, string Folder, string Library, bool Mine, string State, DateTimeOffset? LastRead, int Pictures, int Added, int Missing,
    int Unsupported, string UnsupportedKinds, int Failed, int Skipped, bool Truncated, int PendingMissing, long? Run);

/// <summary>A person a folder can fill the library of.</summary>
public sealed record LibraryChoice(Guid Person, string Name);

/// <summary>What the page that adds a source offers: the folders of the last look (null state: none yet), and the people.</summary>
public sealed record SourceChoices(string? State, IReadOnlyList<string> Folders, long? Run, IReadOnlyList<LibraryChoice> People);

/// <param name="Folder">The name of a folder of the last look.</param><param name="Person">Whose library it fills.</param>
public sealed record AddSourceInput(string Folder, Guid Person);

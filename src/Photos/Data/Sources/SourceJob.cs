namespace Photos.Sources;

/// <summary>The payload of one part of a read: which source, which read of it (an older one does nothing) and which part.</summary>
public sealed record SourceJob(Guid Source, int Generation, int Part);

/// <summary>Where the read job keeps a copy of a new file while it takes it (deleted at once); it lies in the data folder, never on the drive.</summary>
public sealed record SourceTemp(string Folder);

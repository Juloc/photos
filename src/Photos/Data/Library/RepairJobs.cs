namespace Photos.Library;

/// <summary>The payload of one part of making small pictures again: whose (null: everybody's), after which asset it goes on, and which part.</summary>
public sealed record RebuildJob(Guid? Person, Guid After, int Part);

/// <summary>The payload of one part of taking copies without a row into a library: whose, after which copy it goes on, and which part.</summary>
public sealed record RecoverJob(Guid Person, Guid After, int Part);

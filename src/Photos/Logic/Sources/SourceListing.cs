namespace Photos.Sources;

/// <summary>Lists one folder through the gate, a part at a time, so that a long folder is many short accesses and none of them runs into the limit for being long.</summary>
public static class SourceListing
{
    private const int Part = 500;

    /// <summary>The entries of a folder, at most <paramref name="most"/>; <c>Cut</c> when there are more. A fault of the folder (not there, not readable) is thrown as it is.</summary>
    public static async Task<(List<SourceEntry> Entries, bool Cut)> AllAsync(SourceGate gate, ISourceFs fs, string folder, int most, CancellationToken ct)
    {
        var entries = new List<SourceEntry>();
        var walk = fs.List(folder).GetEnumerator();       // nothing is read before the first step, which is inside the gate
        try
        {
            while (true)
            {
                var part = await gate.RunAsync(() =>
                {
                    var next = new List<SourceEntry>(Part);
                    while (next.Count < Part && walk.MoveNext()) next.Add(walk.Current);
                    return next;
                }, ct);
                entries.AddRange(part);
                if (entries.Count > most) { entries.RemoveRange(most, entries.Count - most); return (entries, true); }
                if (part.Count < Part) return (entries, false);
            }
        }
        finally { await gate.CloseAsync(walk); }
    }
}

namespace Photos.Library;

/// <summary>
/// Where the originals tree may be (decision 1): <c>/originals</c> (a storage drive is mounted there), else <c>BASE_DATA/originals</c>. This only names the two folders; nothing here touches a disk. Which one is the tree is found by
/// <see cref="OriginalsTree"/>, through the gate, when a job or a person's download needs it.
/// </summary>
public sealed class OriginalsRoot(string mount, string fallback)
{
    public const string Mount = "/originals";

    public string MountPath { get; } = Path.GetFullPath(mount);
    public string Fallback { get; } = Path.GetFullPath(fallback);

    /// <summary>The folders in the order in which they are tried.</summary>
    public IReadOnlyList<string> Candidates => [MountPath, Fallback];
}

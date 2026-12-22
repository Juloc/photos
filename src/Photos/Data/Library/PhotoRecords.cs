namespace Photos.Library;

/// <summary>A picture that the upload door has written to a temporary file in the inbox and checked (its first bytes, its size, its facts); not yet stored. <see cref="Sha256"/> is the hash of the whole file.</summary>
public sealed record PhotoDraft(string TmpPath, byte[] Sha256, long Bytes, string MediaType, int Width, int Height, int? Orientation, DateTime? TakenLocal, TimeSpan? Offset, double? Latitude, double? Longitude, string? Camera, string? Lens, string FileName)
{
    /// <summary>The time of the person's file as the browser told it; it counts only for a picture without a day taken.</summary>
    public DateTimeOffset? FileTime { get; init; }

    /// <summary>The tile and the viewer copy were made from the temporary file.</summary>
    public bool Derived { get; init; }

    /// <summary>The file stays when the picture was there already (a copy without a row that is taken back: it is not thrown away on the word of a row).</summary>
    public bool KeepSource { get; init; }
}

/// <summary>The facts an asset row holds of a picture, from an upload or from a file of a folder.</summary>
public sealed record AssetFacts(byte[] Sha256, long Bytes, string MediaType, int Width, int Height, int? Orientation, DateTime? TakenLocal, TimeSpan? Offset, double? Latitude, double? Longitude, string? Camera, string? Lens)
{
    public static AssetFacts Of(PhotoDraft d) => new(d.Sha256, d.Bytes, d.MediaType, d.Width, d.Height, d.Orientation, d.TakenLocal, d.Offset, d.Latitude, d.Longitude, d.Camera, d.Lens);
}

/// <summary>What storing a draft did: the asset, the library row, and whether the bytes were already there (the second upload of the same file only adds the row).</summary>
public sealed record UploadedPhoto(Guid Asset, Guid Item, bool Duplicate);

/// <summary>One photo of the timeline: the asset (the id of every address), the moment shown in the camera's clock, whether it is a favourite and whether its derived files exist.</summary>
public sealed record TimelineRow(Guid Asset, DateTime ShownAt, bool Favourite, bool Derived, string Kind);

/// <summary>A page of the timeline, newest first, and the cursor of the next (null at the end).</summary>
public sealed record TimelineList(IReadOnlyList<TimelineRow> Rows, string? Next);

/// <summary>A neighbour in the viewer: the asset and whether its tile exists.</summary>
public sealed record Neighbour(Guid Asset, bool Derived);

/// <summary>Everything the viewer shows of one photo: the facts, the favourite mark, the neighbours in the order of the timeline and the place in its day.</summary>
public sealed record ViewerData(Guid Asset, DateTime ShownAt, bool DayKnown, bool Favourite, bool Derived, string FileName, string MediaType, long Bytes, int? Width, int? Height,
    double? Lat, double? Lon, string? Camera, string? Lens, int PositionInDay, int CountInDay, IReadOnlyList<Neighbour> Newer, IReadOnlyList<Neighbour> Older, string? Folder, bool HasOriginal)
{
    public string Caption { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<ViewerAlbum> Albums { get; init; } = [];

    /// <summary>No day taken: the day shown is the time of the file.</summary>
    public bool DayFromFile { get; init; }
}

/// <summary>An album that holds the picture of the viewer: <see cref="Mine"/> may be changed, <see cref="Cover"/> says the picture is its chosen cover.</summary>
public sealed record ViewerAlbum(Guid Id, string Title, bool Mine, bool Cover);

/// <summary>One photo in the bin: when it went in (it is removed 30 days later). One of a folder is then only hidden: the file stays.</summary>
public sealed record BinRow(Guid Asset, DateTimeOffset DeletedAt, bool Derived, bool FromFolder);

/// <summary>What a door needs to answer a file of a photo the person may see: what it is, the hash (the name of the derived files), the stored edit, and the path in the originals tree (null for a picture that waits in the inbox or lies only in a folder that is read in place).</summary>
public sealed record OpenedPhoto(Guid Asset, string? Path, string MediaType, byte[] Sha256, string FileName, string? EditJson, bool Derived)
{
    /// <summary>For a picture without a path in the tree: where the person's own sources have it now.</summary>
    public IReadOnlyList<SourcePlace> Places { get; init; } = [];

    /// <summary>The original waits in the inbox of the data folder.</summary>
    public bool InInbox { get; init; }

    /// <summary>The original is in the tree and the inbox copy is still there.</summary>
    public bool Kept { get; init; }

    /// <summary>The marker of the originals tree, null while there is none.</summary>
    public string? TreeMarker { get; init; }

    /// <summary>Where the picture stands in the timeline of the person whose row it is.</summary>
    public DateTime ShownAt { get; init; }
}

/// <summary>A file of a source folder as it was read: its path below the folder, its size and its last write time (ticks).</summary>
public sealed record SourcePlace(string Folder, string Path, long Bytes, long Modified);

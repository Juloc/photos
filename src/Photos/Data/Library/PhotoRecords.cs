namespace Photos.Library;

/// <summary>A picture that the upload door has written to a temporary file in the originals folder and checked (its first bytes, its size, its facts); not yet stored. <see cref="Sha256"/> is the hash of the whole file.</summary>
public sealed record PhotoDraft(string TmpPath, byte[] Sha256, long Bytes, string MediaType, int Width, int Height, int? Orientation, DateTime? TakenLocal, TimeSpan? Offset, double? Latitude, double? Longitude, string? Camera, string? Lens, string FileName);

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
    double? Lat, double? Lon, string? Camera, string? Lens, int PositionInDay, int CountInDay, IReadOnlyList<Neighbour> Newer, IReadOnlyList<Neighbour> Older);

/// <summary>One photo in the bin: when it went in (it is removed 30 days later).</summary>
public sealed record BinRow(Guid Asset, DateTimeOffset DeletedAt, bool Derived);

/// <summary>What a door needs to answer a file of a photo the person may see: where the bytes are, what they are, the hash (the name of the derived files) and the stored edit.</summary>
public sealed record OpenedPhoto(Guid Asset, string Path, string MediaType, byte[] Sha256, string FileName, string? EditJson, bool Derived);

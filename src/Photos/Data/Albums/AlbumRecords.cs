using Photos.Library;

namespace Photos.Albums;

/// <summary>One album as a list shows it: its cover (a picture the person sees, or none while it is empty), how many pictures the person sees in it and the first and last day of those.</summary>
public sealed record AlbumRow(Guid Id, string Title, bool Mine, string Sort, int Photos, DateOnly? From, DateOnly? To, Guid? Cover, bool CoverDerived);

/// <summary>One page of an album in its order (by day, oldest first, or by hand) and the cursor of the next (null at the end).</summary>
public sealed record AlbumPageData(AlbumRow Album, IReadOnlyList<TimelineRow> Rows, string? Next);

/// <param name="Id">The step an "Undo" takes (empty for a page's own call).</param><param name="Album">The new album.</param>
public sealed record AlbumMade(Guid Id, Guid Album);

/// <summary>The limits of albums, tags and captions.</summary>
public static class AlbumLimits
{
    public const int MaxTitle = 120, MaxPerAlbum = 3000, MaxAlbums = 500, MaxPerCall = 200, MaxTag = 40, MaxTags = 30, MaxCaption = 2000;
}

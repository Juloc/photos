using Base.Core;

namespace Photos.Library;

/// <summary>The permissions of the library (SEC-03): a member reads and writes their own photos; only the role admin, which holds every permission and names none, says which folder fills whose library.</summary>
public static class PhotoPermissions
{
    public const string Read = "photos.read", Write = "photos.write", Sources = "photos.sources";
}

/// <summary>The settings of the library and what follows from them (OPS-03): the largest picture of an upload in megabytes, and how much may wait in the inbox for the storage drive in gigabytes.</summary>
public static class PhotoLimits
{
    public const string MaxMbKey = "photos.max_mb";
    public const int DefaultMaxMb = 200, MaxMbLimit = 4096;
    public const string InboxGbKey = "photos.inbox_gb";
    public const int DefaultInboxGb = 20, MaxInboxGb = 100_000;

    /// <summary>The inbox limit in bytes from the stored text of the setting, the default when it is missing or wrong.</summary>
    public static long InboxBytes(string? storedJson) =>
        (int.TryParse(storedJson, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var gb) && gb >= 1 && gb <= MaxInboxGb ? gb : DefaultInboxGb) * 1024L * 1024L * 1024L;

    /// <summary>Megabytes as bytes (a megabyte is 1024 x 1024 bytes).</summary>
    public static long Bytes(int mb) => mb * 1024L * 1024L;

    /// <summary>The largest upload from the stored text of the setting (a JSON number), the default when it is missing or wrong.</summary>
    public static long MaxBytes(string? storedJson) =>
        Bytes(int.TryParse(storedJson, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var mb) && mb >= 1 && mb <= MaxMbLimit ? mb : DefaultMaxMb);
}

/// <summary>The stable codes of what can go wrong with a photo (CODE-04); each has a text <c>err.&lt;code&gt;</c>.</summary>
public static class PhotoErrors
{
    public const string TooLarge = "photos.too_large", Empty = "photos.empty", NotAPicture = "photos.not_a_picture", Unreadable = "photos.unreadable", Failed = "photos.failed", None = "photos.none", Busy = "photos.busy", InboxFull = "photos.inbox_full";
    public const string Unchanged = "photos.unchanged", AlbumFull = "photos.album_full", TooManyAlbums = "photos.too_many_albums", TooManyTags = "photos.too_many_tags", UndoStale = "photos.undo_stale", ZipTooMany = "photos.zip_too_many", Gone = "photos.gone_for_good";

    public static Error Refused(string code) => new(ErrorKind.Conflict, code, code switch
    {
        Unchanged => "Nothing was changed.",
        AlbumFull => "The album is full.",
        TooManyAlbums => "There are too many albums.",
        TooManyTags => "A picture has too many tags.",
        UndoStale => "It was changed since, so it cannot be undone.",
        Gone => "It is removed for good and cannot be brought back.",
        _ => "Too many pictures for one download.",
    });

    public static Error Of(string code) => code switch
    {
        TooLarge => new(ErrorKind.TooLarge, code, "The picture is larger than this server takes."),
        Busy => new(ErrorKind.TooMany, code, "Too many uploads at once.", RetryAfter: 5),
        InboxFull => new(ErrorKind.Conflict, code, "Too much waits for the storage drive, or the disk is nearly full."),
        _ => Error.Invalid(code, "The file could not be taken as a picture."),
    };
}

namespace Photos.Library;

/// <summary>
/// Where a picture without a day taken stands: at the time of its file, when that is one a person can mean. A file time is an instant; the timeline shows a wall clock, so it is shown in the zone of the person whose library it fills.
/// </summary>
public static class FileTimes
{
    // older than any digital picture (and FAT writes 1 January 1980 for "no time"), or later than tomorrow: a clock that was wrong
    private static readonly DateTimeOffset Oldest = new(1980, 1, 2, 0, 0, 0, TimeSpan.Zero);

    public static long OldestTicks => Oldest.UtcTicks;

    public static DateTime? Wall(DateTimeOffset? fileTime, TimeZoneInfo zone, DateTimeOffset now) =>
        fileTime is { } t && t >= Oldest && t <= now.AddDays(2) ? DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(t, zone).DateTime, DateTimeKind.Unspecified) : null;

    /// <summary>The instant of a file's time as a folder read keeps it (ticks, UTC); null for a number that is no time.</summary>
    public static DateTimeOffset? FromTicks(long ticks) => ticks > 0 && ticks <= DateTime.MaxValue.Ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    /// <summary>The instant of a browser's <c>File.lastModified</c> (milliseconds since 1970); null for a number that is none.</summary>
    public static DateTimeOffset? FromMilliseconds(long ms) => ms > 0 && ms < DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
}

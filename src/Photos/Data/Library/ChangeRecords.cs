using Base.Core;

namespace Photos.Library;

/// <summary>The answer of a change: <see cref="Id"/> is what an "Undo" takes (empty for a page's own call), <see cref="Changed"/> how many pictures it changed.</summary>
public sealed record Changed(Guid Id, int Count);

/// <summary>Some of the caller's pictures, by the id of their asset.</summary>
public sealed record PhotosInput(Guid[] Photos);

/// <summary>A move to the bin: what was binned, and whether a picture of a folder was among them (it is only hidden in the end, the file stays).</summary>
public sealed record Binned(Guid Id, int Count, bool FromFolder);

/// <summary>The mark to set on some pictures.</summary>
public sealed record FavouriteInput(Guid[] Photos, bool On);

/// <summary>Words to add to and to take from some pictures.</summary>
public sealed record TagsInput(Guid[] Photos, string[]? Add = null, string[]? Remove = null);

/// <param name="Photo">The picture.</param><param name="Caption">The new text; empty takes it away.</param>
public sealed record CaptionInput(Guid Photo, string Caption);

/// <summary>What was deleted for good: <see cref="Hidden"/> pictures of a folder are only hidden, the file stays.</summary>
public sealed record DeletedForGood(int Deleted, int Hidden);

/// <summary>Checks of a list of pictures and of words.</summary>
public static class Inputs
{
    /// <summary>The distinct ids, 1 to <paramref name="max"/> of them; a list that is empty or longer is a wrong field.</summary>
    public static Guid[] Photos(Validator v, string field, Guid[]? photos, int max)
    {
        var distinct = (photos ?? []).Distinct().ToArray();
        if (distinct.Length == 0) v.Fail(field, Validator.Required);
        else if (distinct.Length > max) v.Fail(field, Validator.TooLong);
        return distinct;
    }

    /// <summary>A tag: trimmed, blanks folded, no control character, 1 to 40 characters; null when it is none.</summary>
    public static string? Tag(string? text)
    {
        var tag = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return tag.Length is 0 or > Albums.AlbumLimits.MaxTag || tag.Any(char.IsControl) ? null : tag;
    }
}

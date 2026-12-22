using System.Globalization;
using System.Text.Json;

namespace Photos.Import;

/// <summary>What a JSON file of an export says, as data only. Text is kept as text and shown encoded, never as markup.</summary>
public sealed record TakeoutFacts(string? Title, string? Description, DateTimeOffset? Taken, double? Latitude, double? Longitude, bool Favourite, bool Trashed, bool Album);

/// <summary>Reads a picture's JSON or an album's. A file that is no such JSON gives null.</summary>
public static class TakeoutJson
{
    public const int MaxBytes = 256 * 1024, MaxTitle = 500, MaxDescription = 5000;

    public static TakeoutFacts? Read(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > MaxBytes) return null;
        if (bytes.Span.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("albumData", out var data) && data.ValueKind == JsonValueKind.Object) root = data;       // an older form of an album's file
            var taken = Time(root, "photoTakenTime");
            var (lat, lon) = Place(root);
            return new TakeoutFacts(Text(root, "title", MaxTitle), Text(root, "description", MaxDescription), taken, lat, lon, True(root, "favorited"), True(root, "trashed"),
                taken is null && !root.TryGetProperty("creationTime", out _) && (root.TryGetProperty("date", out _) || root.TryGetProperty("access", out _)));
        }
        // a lone half of a surrogate pair is only found when the text is read
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    private static string? Text(JsonElement e, string name, int max)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return null;
        var clean = new string([.. v.GetString()!.Where(c => !char.IsControl(c) || c is '\n')]).Trim();
        if (clean.Length > max) clean = clean[..(char.IsHighSurrogate(clean[max - 1]) ? max - 1 : max)];
        return clean.Length == 0 ? null : clean;
    }

    private static bool True(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? Time(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var t) || t.ValueKind != JsonValueKind.Object || !t.TryGetProperty("timestamp", out var v)) return null;
        var seconds = v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var a) ? a
            : v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var b) ? b : (long?)null;
        // from 1900 to 2100; 0 is "never set"
        return seconds is { } s && s != 0 && s is > -2_208_988_800 and < 4_102_444_800 ? DateTimeOffset.FromUnixTimeSeconds(s) : null;
    }

    private static (double?, double?) Place(JsonElement e)
    {
        if (!e.TryGetProperty("geoData", out var g) || g.ValueKind != JsonValueKind.Object
            || !g.TryGetProperty("latitude", out var la) || la.ValueKind != JsonValueKind.Number || !g.TryGetProperty("longitude", out var lo) || lo.ValueKind != JsonValueKind.Number) return (null, null);
        if (!la.TryGetDouble(out var lat) || !lo.TryGetDouble(out var lon)) return (null, null);
        return Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180 && !(lat == 0 && lon == 0) ? (lat, lon) : (null, null);
    }
}

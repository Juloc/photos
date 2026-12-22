using System.Text.RegularExpressions;

namespace Photos.Import;

/// <summary>A JSON file of a folder: its name, and the title inside it (the file name the picture had at Google), when it has one.</summary>
public sealed record Sidecar(string Name, string? Title);

/// <summary>
/// The odd names of a Google export, as pure rules: which JSON belongs to which picture of the same folder (the two may lie in different zips), and which folders are albums. Google cuts long names off, calls the JSON
/// <c>name.jpg.json</c> or <c>name.jpg.supplemental-metadata.json</c> (the long word cut off too), puts the <c>(1)</c> of a second picture of one name after the ending of the JSON's name, and gives an edited picture none of its own.
/// </summary>
public static partial class TakeoutNames
{
    private const string Supplemental = "supplemental-metadata";

    /// <summary>A JSON name this long may have been cut off (Google cuts at about 46 characters before ".json").</summary>
    private const int CutFrom = 40;

    private static readonly string[] Edited = ["-edited", "-bearbeitet", "-modifié", "-editado", "-modificato", "-bewerkt"];

    [GeneratedRegex(@"\((\d{1,4})\)$", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    [GeneratedRegex(@"^(Photos from|Fotos von|Fotos aus) \d{4}(\(\d+\))?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Year();

    private sealed record Json(string Name, string Target, int N, string? Title);

    /// <summary>For every picture name that has one, the name of its JSON.</summary>
    public static IReadOnlyDictionary<string, string> Pair(IReadOnlyCollection<string> pictures, IReadOnlyCollection<Sidecar> sidecars)
    {
        var jsons = sidecars.Select(Parse).ToList();
        var exact = new Dictionary<(string, int), Json>();
        foreach (var json in jsons.OrderBy(j => j.Name.Length).ThenBy(j => j.Name, StringComparer.Ordinal)) exact.TryAdd((json.Target, json.N), json);
        var byTitle = jsons.Where(j => j.Title is not null).ToLookup(j => (j.Title!, j.N));
        var cut = jsons.Where(j => j.Name.Length - ".json".Length >= CutFrom).ToList();

        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var wanted = pictures.Distinct(StringComparer.Ordinal).ToList();
        foreach (var picture in wanted)
            if (Find(picture, wanted, exact, byTitle, cut) is { } own) found[picture] = own;
        // an edited picture has no JSON of its own: it takes the one of the picture it was made from
        foreach (var picture in wanted.Where(p => !found.ContainsKey(p)))
            if (Original(picture) is { } original && Find(original, wanted, exact, byTitle, cut) is { } theirs) found[picture] = theirs;
        return found;
    }

    private static string? Find(string picture, IReadOnlyList<string> all, Dictionary<(string, int), Json> exact, ILookup<(string, int), Json> byTitle, List<Json> cut)
    {
        if (exact.TryGetValue((picture, 0), out var same)) return same.Name;
        var (plain, n) = Numbered(picture);
        if (n > 0 && exact.TryGetValue((plain, n), out var moved)) return moved.Name;
        if (byTitle[(plain, n)].FirstOrDefault() is { } titled) return titled.Name;
        // a name cut off: the JSON's is a beginning of the picture's, and of no other picture's unless its title says which
        var beginnings = cut.Where(j => j.N == n && plain.Length > j.Target.Length && plain.StartsWith(j.Target, StringComparison.Ordinal)).OrderByDescending(j => j.Target.Length).ToList();
        if (beginnings.FirstOrDefault(j => j.Title == picture) is { } named) return named.Name;
        return beginnings.Count > 0 && beginnings[0].Title is null && all.Count(p => Numbered(p) is var (other, m) && m == n && other.StartsWith(beginnings[0].Target, StringComparison.Ordinal)) == 1 ? beginnings[0].Name : null;
    }

    private static Json Parse(Sidecar sidecar)
    {
        var target = sidecar.Name[..^".json".Length];
        var (rest, n) = Trailing(target);
        target = rest;
        var dot = target.LastIndexOf('.');
        if (dot > 0 && dot < target.Length - 1 && Supplemental.StartsWith(target[(dot + 1)..], StringComparison.OrdinalIgnoreCase) && target[..dot].Contains('.'))
        {
            target = target[..dot];
            if (n == 0) (target, n) = Trailing(target);
        }
        return new Json(sidecar.Name, target, n, sidecar.Title);
    }

    private static (string, int) Trailing(string text)
    {
        var m = Number().Match(text);
        return m.Success && m.Index > 0 ? (text[..m.Index], int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)) : (text, 0);
    }

    /// <summary>"IMG(1).jpg" is "IMG.jpg", the first of its name.</summary>
    private static (string Plain, int N) Numbered(string name)
    {
        var dot = name.LastIndexOf('.');
        if (dot <= 0) return (name, 0);
        var (stem, n) = Trailing(name[..dot]);
        return (stem + name[dot..], n);
    }

    /// <summary>The picture an edited one was made from ("IMG-edited.jpg" from "IMG.jpg"), or null.</summary>
    public static string? Original(string name)
    {
        var dot = name.LastIndexOf('.');
        if (dot <= 0) return null;
        var (stem, n) = Trailing(name[..dot]);
        foreach (var suffix in Edited)
            if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && stem.Length > suffix.Length)
                return stem[..^suffix.Length] + (n > 0 ? $"({n})" : "") + name[dot..];
        return null;
    }

    /// <summary>"Photos from 2019" and its German form are Google's own groups by year, no albums.</summary>
    public static bool IsYearFolder(string folder) => Year().IsMatch(folder[(folder.LastIndexOf('/') + 1)..]);

    /// <summary>Whether a folder belongs to Google Photos in an export of several products ("Takeout/Google Photos/...", "Takeout/Google Fotos/...").</summary>
    public static bool InGooglePhotos(string folder)
    {
        var parts = folder.Split('/');
        return parts.Length >= 2 && parts[0].Equals("Takeout", StringComparison.OrdinalIgnoreCase)
            && (parts[1].StartsWith("Google Photo", StringComparison.OrdinalIgnoreCase) || parts[1].StartsWith("Google Foto", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The names under which an album keeps its own facts.</summary>
    public static bool IsAlbumFile(string name) =>
        name.ToLowerInvariant() is "metadata.json" or "metadaten.json" or "métadonnées.json" or "metadatos.json" or "metadati.json" or "metadados.json";
}

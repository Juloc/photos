using Base.Web.Files;

namespace Photos.Library;

/// <summary>The names inside a zip: the file name of the picture, cleaned so it can never leave its folder (no path, no <c>..</c>, no control or direction character), a second one of a name numbered.</summary>
public sealed class ZipNames
{
    private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);

    public string Take(string? name, string fallback)
    {
        var clean = FileNames.Clean(string.IsNullOrWhiteSpace(name) ? fallback : name);
        if (_taken.Add(clean)) return clean;
        var dot = clean.LastIndexOf('.');
        var (stem, ending) = dot > 0 ? (clean[..dot], clean[dot..]) : (clean, "");
        for (var n = 2; ; n++)
        {
            var next = $"{stem} ({n}){ending}";
            if (_taken.Add(next)) return next;
        }
    }
}

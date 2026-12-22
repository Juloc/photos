using Base.Ui;

namespace Photos.Library;

/// <summary>Karte: the map comes later; an empty state says so.</summary>
[Page("/map", PhotoPermissions.Read)]
public sealed class MapPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("nav.map");
        page.Add(new EmptyState("globe", "map.empty", "map.empty_text"));
    }
}

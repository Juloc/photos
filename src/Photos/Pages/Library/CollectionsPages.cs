using Base.Ui;

namespace Photos.Library;

/// <summary>Sammlungen: albums, people and places come later; for now a calm empty page (this slice has no albums).</summary>
[Page("/collections", PhotoPermissions.Read)]
public sealed class CollectionsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("nav.collections");
        page.Add(new EmptyState(Ic.Grid, "collections.empty", "collections.empty_text"));
        page.Add(new El(Tag.P, new LinkButton("/bin", "photos.bin", ButtonKind.Quiet) { IconName = Ic.Trash }).Class("muted"));
    }
}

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

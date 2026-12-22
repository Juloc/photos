using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Base.Web.Settings;

namespace Photos.Library;

/// <summary>The settings: the areas (the look, the account, the installation) as the base lists them; the photo library's own area is <c>/settings/photos</c>.</summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("narrow stack");
        page.Add(new SettingsAreas());
    }
}

/// <summary>The settings of the library: the largest picture of an upload in megabytes (<c>photos.max_mb</c>, default 200) and the inbox limit in gigabytes (<c>photos.inbox_gb</c>, default 20). For whoever may change the installation's settings.</summary>
[Page("/settings/photos", BasePermissions.Settings, MaxBody = 4096)]
public sealed class PhotoSettingsPage(ReadInstallationSettings read, SaveInstallationSettings save, SettingRules rules) : Page
{
    private static readonly SettingField[] Fields =
    [
        SettingField.Number(PhotoLimits.MaxMbKey, "settings.photos_max", 1, PhotoLimits.MaxMbLimit, PhotoLimits.DefaultMaxMb, "settings.photos_max_hint"),
        SettingField.Number(PhotoLimits.InboxGbKey, "settings.photos_inbox", 1, PhotoLimits.MaxInboxGb, PhotoLimits.DefaultInboxGb, "settings.photos_inbox_hint"),
    ];
    private IReadOnlyDictionary<string, string> _stored = new Dictionary<string, string>();

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _stored = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var (input, error) = SettingsGroup.Read(form, Fields, rules, SettingScope.Instance);
        if (error is not null) return PageResult.Again(error);
        var result = await c.Run(save, input!);
        return result.Ok ? PageResult.Redirect("/settings/photos", "settings.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("settings.photos").Layout("narrow stack");
        page.Add(new SettingsGroup("settings.photos", Fields, _stored, Form, "/settings/photos"));
    }
}

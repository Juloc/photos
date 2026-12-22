using Base.Accounts;
using Photos.Library;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Photos.Sources;

namespace Photos;

/// <summary>
/// The photo library's part of an app on 1.0: its definition (id, name, roles with their permissions, migrations) and the four calls of the base. Everything else (the data sources,
/// the accounts, the door, the guard, the headers, the texts and files) is the base's.
/// </summary>
public static class PhotosHost
{
    public const string AppIdValue = "photos";

    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(PhotosHost).Assembly, "photos");

    /// <summary>The app's definition. The roles and their permissions are the one table of SEC-03; the role "admin" holds every permission and names none.</summary>
    public static BaseAppOptions Options => new(AppIdValue, "Fotos", typeof(PhotosHost).Assembly)
    {
        Migrations = [Migrations],
        Description = new Localized("The family's own photo library: upload, timeline, viewer, favourites and a bin.", "Die eigene Fotobibliothek der Familie: Hochladen, Zeitleiste, Ansicht, Favoriten und ein Papierkorb."),
        Icon = "image",
        // the derived files and the nightly purge are jobs that survive a restart (decision 734)
        UsesJobs = true,
        // the doors that are no page and no service (SEC-03): the upload of the browser and the files of a photo, each behind the session
        RawDoors =
        [
            new("POST", PhotoDoors.UploadPath, DoorProof.Session),
            new("GET", PhotoDoors.TilePattern, DoorProof.Session),
            new("GET", PhotoDoors.ViewPattern, DoorProof.Session),
            new("GET", SourceDoors.RunPattern, DoorProof.Session),
        ],
        // the largest photo of an upload, in megabytes, and how much may wait in the inbox for the storage drive, in gigabytes (OPS-03)
        Settings =
        [
            SettingRule.Int(PhotoLimits.MaxMbKey, SettingScope.Instance, 1, PhotoLimits.MaxMbLimit),
            SettingRule.Int(PhotoLimits.InboxGbKey, SettingScope.Instance, 1, PhotoLimits.MaxInboxGb),
        ],
        // the menu: the places of the family (ARCHITECTURE "Pages"), and the settings at the foot (and in the person menu)
        Places =
        [
            new("/", "nav.photos", "image", PhotoPermissions.Read),
            new("/map", "nav.map", "globe", PhotoPermissions.Read),
            // the group "Sammlungen" (the heading stands above the places until another group starts, so it comes last)
            new("/albums", "nav.albums", "grid", PhotoPermissions.Read) { NavGroup = "nav.collections" },
            new("/favourites", "photos.favourites", "heart", PhotoPermissions.Read) { NavGroup = "nav.collections" },
            new("/bin", "photos.bin", "trash", PhotoPermissions.Read) { NavGroup = "nav.collections" },
            new("/settings", "settings.title", "sliders", Permissions.Session, Foot: true),
            new("/sources", "sources.title", "folder", PhotoPermissions.Read, SettingsGroup: "settings.group.app", SubKey: "sources.place_sub"),
            new("/settings/photos", "settings.photos", "image", BasePermissions.Settings, SettingsGroup: "settings.group.app", SubKey: "settings.photos_sub"),
        ],
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator", "Administration")),
            new("member", new Localized("Member", "Mitglied"), [PhotoPermissions.Read, PhotoPermissions.Write]),
        ],
    };

    /// <summary>
    /// Makes the app. The connection string comes from the setting BASE_DB. <paramref name="configure"/> lets a test change the host (for example the test server); <paramref name="options"/> lets it
    /// change the app's definition.
    /// </summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        var definition = options is null ? Options : options(Options);
        // the originals tree and the inbox before it (decision 11): nothing here touches the tree, its drive may sleep; a test puts its own disk, time limit and free space in before this
        builder.Services.AddSingleton(sp =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            return new OriginalsRoot(configuration["PHOTOS_ORIGINALS"] ?? OriginalsRoot.Mount, Path.Combine(configuration["BASE_DATA"] ?? "data", "originals"));
        });
        builder.Services.TryAddSingleton<ITreeFs, DiskTreeFs>();
        builder.Services.TryAddSingleton(new TreeGate(new SourceGate(TreeGate.DefaultLimit)));
        builder.Services.TryAddSingleton<IDiskSpace, DiskSpace>();
        builder.Services.AddSingleton<OriginalsTree>();
        builder.Services.AddSingleton(sp => new Inbox(sp.GetRequiredService<IConfiguration>()["BASE_DATA"] ?? "data", sp.GetRequiredService<IDiskSpace>()));
        builder.Services.AddSingleton<InboxKeeper>();
        builder.Services.AddSingleton<InboxMover>();
        builder.Services.AddSingleton<InboxRecovery>();
        builder.Services.AddSingleton<PictureRebuild>();
        builder.Services.TryAddSingleton(new MountTable(MountTable.ReadSystem));
        builder.Services.AddSingleton<DerivedCache>(sp => new DerivedCache(Path.Combine(sp.GetRequiredService<IConfiguration>()["BASE_DATA"] ?? "data", "cache")));
        // folders read in place (decision 3): nothing here touches the drive; a test puts its own disk and time limit in before this
        builder.Services.TryAddSingleton<SourceRoot>(sp => new SourceRoot(sp.GetRequiredService<IConfiguration>()["PHOTOS_SOURCES"] ?? SourceRoot.Mount));
        builder.Services.TryAddSingleton<ISourceFs, DiskSourceFs>();
        builder.Services.TryAddSingleton(new SourceGate(SourceGate.DefaultLimit));
        builder.Services.AddSingleton<SourceAccess>();
        builder.Services.AddSingleton<SourceFolders>();
        builder.Services.AddSingleton<SourceWalk>();
        builder.Services.AddSingleton<SourceReader>();
        builder.Services.AddSingleton<Photos.Import.GoogleImporter>();       // the move from Google, part by part
        builder.Services.AddSingleton<IJobHandler, Photos.Import.GoogleImportHandler>(); // kind "google"
        builder.Services.AddSingleton<ZipDownload>();                       // the zip download: made while it is sent
        builder.Services.AddSingleton(sp => new SourceTemp(Path.Combine(sp.GetRequiredService<IConfiguration>()["BASE_DATA"] ?? "data", "tmp-sources")));
        builder.Services.AddSingleton<IJobHandler, SourceReadHandler>();    // kind "source": reads a folder, part by part
        builder.Services.AddSingleton<IJobHandler, SourceFoldersHandler>(); // kind "folders": which folders can be chosen, when a person asks
        builder.Services.AddSingleton<IJobHandler, RebuildHandler>();      // kind "rebuild": small pictures that are gone, when a person presses for it
        builder.Services.AddSingleton<IJobHandler, RecoverHandler>();      // kind "recover": copies without a row into a library, when an administrator presses for it
        builder.Services.AddSingleton<IJobHandler, InboxHandler>();        // kind "inbox": from the inbox into the originals tree
        builder.Services.AddSingleton<IJobHandler, PurgeHandler>();        // kind "purge": the bin after 30 days and the files no library holds
        builder.Services.AddHostedService<PurgeSchedule>();               // queues the purge once a day
        builder.AddBase(definition);
        var app = builder.Build();
        app.UseBase();
        app.MapBase();
        app.MapPhotoDoors();
        app.MapSourceDoors();
        return app;
    }

    /// <summary>Brings the schema up to date, writes the setup code to the log while there is no account, then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        await app.StartBaseAsync();
        await app.StartAsync();
    }
}

public static class PhotosProgram
{
    public static async Task Main(string[] args)
    {
        // two helpers for scripts/measure.sh, throwaway data only: a person with a real password hash and known one-time codes, and the code of the moment for a made-up secret
        if (args is ["seed-person", var name, var password, var secret, var recoveryPrefix, var count]) { await PhotosTools.SeedPersonAsync(name, password, secret, recoveryPrefix, int.Parse(count)); return; }
        if (args is ["code", var key]) { Console.WriteLine(PhotosTools.CodeNow(key)); return; }

        var app = PhotosHost.Build(args);
        await PhotosHost.StartAsync(app);
        await app.WaitForShutdownAsync();
    }
}

/// <summary>
/// What scripts/measure.sh needs to sign in for real: a person whose password is hashed by the base's own hasher, a made-up authenticator secret, and many one-time recovery
/// codes (a code of the app works once per 30 seconds, so a measurement of twenty sign-ins could not use it). Never a real person: the values come from the script.
/// </summary>
internal static class PhotosTools
{
    public static async Task SeedPersonAsync(string name, string password, string secret, string recoveryPrefix, int count)
    {
        var app = PhotosHost.Build([]);
        await app.StartBaseAsync();
        var users = app.Services.GetRequiredService<UserStore>();
        var hasher = app.Services.GetRequiredService<PasswordHasher>();
        var codes = Enumerable.Range(1, count).Select(i => RecoveryCodes.Hash($"{recoveryPrefix}-{i:0000}"));
        await users.CreateAsync(name, await hasher.HashAsync(password), secret, confirmed: true, codes, [Roles.Admin], replacePending: false);
    }

    public static string CodeNow(string secret) => Totp.Hotp(Base32.Decode(secret), TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
}

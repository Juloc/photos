using System.Net;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Photos.Import;
using Photos.Library;

namespace Photos.Tests;

/// <summary>
/// The move from Google, through the pages and the job, with exports made here: days and places of the JSON and of the picture, pairs split over two zips, albums, the same picture twice, duplicates only recorded, nothing written below the sources
/// root, hostile zips, a second run, a full inbox, a sleeping drive, and another person who sees none of it.
/// </summary>
public sealed class ImportTests
{
    private const long May = 1557000000;       // 4 May 2019, 20:00 UTC
    private const string Photos2019 = "Takeout/Google Photos/Photos from 2019/", Trip = "Takeout/Google Photos/Trip/";

    private static async Task<SourceKit> StartAsync(TimeSpan? limit = null)
    {
        var s = await SourceKit.StartAsync(limit);
        s.Kit.PauseJobs();
        return s;
    }

    private static async Task LookAsync(SourceKit s)
    {
        Assert.Equal(HttpStatusCode.SeeOther, (await s.Post("/import", s.Admin.Token, ("do", "look"))).StatusCode);
        await s.SettleAsync();
    }

    /// <summary>The administrator starts a move for a person, as on the page.</summary>
    private static async Task<HttpResponseMessage> PostStartAsync(SourceKit s, Guid person, string folder = "Export", string? session = null) =>
        await s.Post("/import", session ?? s.Admin.Token, ("folder", folder), ("person", person.ToString()));

    private static async Task MoveAsync(SourceKit s, (Guid Id, string Token) person, string folder = "Export")
    {
        await LookAsync(s);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostStartAsync(s, person.Id, folder)).StatusCode);
        await s.SettleAsync();
    }

    private static Task<string> Numbers(SourceKit s, Guid person) => s.One<string>(
        "select state || ' added=' || added || ' present=' || present || ' albums=' || albums || ' nojson=' || without_json || ' failed=' || failed || ' unsupported=' || unsupported_kinds from imports where person = $1", person);

    private static Task<Guid> ByName(SourceKit s, Guid person, string name) => s.One<Guid>("select asset from library_items where person = $1 and file_name = $2", person, name);

    private static Task<T> Row<T>(SourceKit s, Guid person, Guid asset, string column) =>
        s.One<T>($"select {column} from library_items li join assets a on a.id = li.asset where li.person = $1 and li.asset = $2", person, asset);

    /// <summary>Two zips of one export: a pair split over them, the same picture in a year folder and an album, odd names, kinds not supported, a picture that is none.</summary>
    private static void PutExport(SourceKit s)
    {
        var plain = Takeout.Jpeg(40, 30, 10);
        s.Put("Export/takeout-001.zip", new ZipMaker()
            .Add(Photos2019 + "IMG_1.jpg", plain).Json(Photos2019 + "IMG_1.jpg.json", Takeout.Facts("IMG_1.jpg", May, 48.5, 11.5, "By the <b>lake</b>", favourite: true))
            .Add(Photos2019 + "IMG_2.jpg", Takeout.Jpeg(41, 30, 20, "2018:03:02 10:00:00", place: (52, 13)))
            .Json(Photos2019 + "IMG_2.jpg.supplemental-metadata.json", Takeout.Facts("IMG_2.jpg", May, 48.5, 11.5))
            .Add(Photos2019 + "split.jpg", Takeout.Jpeg(42, 30, 30))
            .Add(Trip + "IMG_1.jpg", plain).Json(Trip + "IMG_1.jpg.json", Takeout.Facts("IMG_1.jpg", May))
            .Json(Trip + "metadata.json", Takeout.Album("Trip to the lake"))
            .Add(Photos2019 + "IMG_9.HEIC", [1, 2, 3]).Add(Photos2019 + "clip.MP4", [4, 5, 6]).Add(Trip + "clip.MP4", [4, 5, 6])
            .Add("Takeout/Drive/other.jpg", Takeout.Jpeg(43, 30, 40)).Text("Takeout/archive_browser.html", "<p>x</p>")
            .Build());
        s.Put("Export/takeout-002.zip", new ZipMaker()
            .Json(Photos2019 + "split.jpg.json", Takeout.Facts("split.jpg", May + 60))
            .Add(Photos2019 + "IMG_1-edited.jpg", Takeout.Jpeg(44, 30, 50))
            .Add(Photos2019 + "lonely.jpg", Takeout.Jpeg(45, 30, 60))
            .Text(Photos2019 + "broken.jpg", "not a picture").Json(Photos2019 + "broken.jpg.json", Takeout.Facts("broken.jpg", May))
            .Json("Takeout/Google Photos/print-subscriptions.json", new { })
            .Build(zip64: true));
    }

    [Fact]
    public async Task An_export_is_read_with_days_places_captions_favourites_and_albums_and_nothing_below_the_sources_is_written()
    {
        await using var s = await StartAsync();
        var me = s.Member;
        PutExport(s);
        var before = s.Snapshot();
        await MoveAsync(s, me);

        // five pictures (IMG_1 once although it is in two folders), one broken, HEIC once and the video once although it is in two folders
        Assert.Equal("done added=5 present=0 albums=1 nojson=1 failed=1 unsupported=heic:1,mp4:1", await Numbers(s, me.Id));
        Assert.Equal(5, await s.Count("select count(*) from library_items where person = $1 and source = 'import'", me.Id));
        Assert.Equal(before, s.Snapshot());
        // every step of the progress page was reached and done
        Assert.Equal(4, await s.Count("select count(distinct e.step) from job_run_events e join imports i on i.run_id = e.job_id where i.person = $1 and e.step_state = 'done'", me.Id));

        var zone = s.Kit.App.Services.GetRequiredService<Zones>().Default;
        var day = DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(May), zone).DateTime, DateTimeKind.Unspecified);
        var one = await ByName(s, me.Id, "IMG_1.jpg");
        Assert.Equal(day, await Row<DateTime>(s, me.Id, one, "li.shown_at"));
        Assert.Equal(48.5, await Row<double>(s, me.Id, one, "li.lat"));
        Assert.Equal("By the <b>lake</b>", await Row<string>(s, me.Id, one, "li.caption"));
        Assert.True(await Row<bool>(s, me.Id, one, "li.favourite"));
        var page = await s.Text($"/p/{one}", me.Token);
        Assert.Contains("By the &lt;b&gt;lake&lt;/b&gt;", page);       // text, never markup
        Assert.Contains("48", page);

        // the day and place in the picture win over the JSON's
        var two = await ByName(s, me.Id, "IMG_2.jpg");
        Assert.Equal(new DateTime(2018, 3, 2, 10, 0, 0), await Row<DateTime>(s, me.Id, two, "li.shown_at"));
        Assert.Equal(1, await s.Count("select count(*) from library_items li join assets a on a.id = li.asset where li.asset = $1 and li.lat is null and li.import_taken is null and a.lat = 52", two));
        Assert.Equal(day.AddMinutes(1), await Row<DateTime>(s, me.Id, await ByName(s, me.Id, "split.jpg"), "li.shown_at"));
        // the edited one takes the JSON of the picture it was made from
        Assert.Equal(day, await Row<DateTime>(s, me.Id, await ByName(s, me.Id, "IMG_1-edited.jpg"), "li.shown_at"));
        Assert.Equal(1, await s.Count("select count(*) from albums where owner = $1 and title = 'Trip to the lake'", me.Id));
        Assert.Equal(one, await s.One<Guid>("select li.asset from album_items ai join library_items li on li.id = ai.item"));

        // the way of an upload: in the tree by its day, the inbox empty, small pictures made
        Assert.Equal(5, s.TreeFiles().Length);
        Assert.Equal(0, await s.Count("select count(*) from assets where derived_at is null or inbox_since is not null"));
        Assert.Contains(s.TreeFiles(), f => f.Contains(Path.Combine("2019", "05")));

        var shown = await s.Text("/import", me.Token);
        Assert.Contains("Der Umzug ist fertig", shown);
        Assert.Contains("1 HEIC, 1 MP4", shown);
        Assert.Contains("broken.jpg", shown);
    }

    [Fact]
    public async Task Running_it_again_takes_only_what_is_new_and_brings_nothing_back_that_the_person_put_away()
    {
        await using var s = await StartAsync();
        var me = s.Member;
        PutExport(s);
        var already = Takeout.Jpeg(46, 30, 70);
        s.Put("Export/takeout-003.zip", new ZipMaker().Add(Photos2019 + "IMG_7.jpg", already).Build());
        await MoveAsync(s, me);
        var one = await ByName(s, me.Id, "IMG_1.jpg");
        var album = await s.One<Guid>("select id from albums");

        // the person takes a picture out of the album, puts one in the bin and deletes another for good
        await s.Post($"/albums/{album}/remove", me.Token, ("photo", one.ToString()));
        var split = await ByName(s, me.Id, "split.jpg");
        await s.Post($"/p/{split}/trash", me.Token);
        var lonely = await ByName(s, me.Id, "lonely.jpg");
        await s.Post($"/p/{lonely}/trash", me.Token);
        await s.Post($"/p/{lonely}/delete", me.Token);
        await s.SettleAsync();

        s.Put("Export/takeout-004.zip", new ZipMaker().Add(Photos2019 + "IMG_8.jpg", Takeout.Jpeg(47, 30, 80)).Build());
        await MoveAsync(s, me);
        Assert.Equal("done added=1 present=6 albums=1 nojson=3 failed=1 unsupported=heic:1,mp4:1", await Numbers(s, me.Id));
        Assert.Equal(1, await s.Count("select count(*) from albums"));
        Assert.Equal(0, await s.Count("select count(*) from album_items"));
        Assert.Equal(1, await s.Count("select count(*) from library_items where asset = $1 and deleted_at is not null", split));
        Assert.Equal(0, await s.Count("select count(*) from library_items where asset = $1", lonely));

        // a deleted album is not made again
        await s.Db.ExecuteAsync("delete from albums");
        await MoveAsync(s, me);
        Assert.Equal(0, await s.Count("select count(*) from albums"));
        Assert.Equal("done added=0 present=7 albums=0 nojson=3 failed=1 unsupported=heic:1,mp4:1", await Numbers(s, me.Id));
    }

    [Fact]
    public async Task A_picture_the_person_has_already_is_only_linked()
    {
        await using var s = await StartAsync();
        var me = s.Member;
        var other = await s.Kit.AddPersonAsync("Other", "member");
        var bytes = SourceKit.Png(20);
        var mine = await AlbumKit.UploadAsync(s, me, 20, "mine.png");
        var theirs = await AlbumKit.UploadAsync(s, other, 21, "theirs.png");
        s.Put("Export/a.zip", new ZipMaker()
            .Add(Photos2019 + "mine.png", bytes).Json(Photos2019 + "mine.png.json", Takeout.Facts("mine.png", May, 48.5, 11.5, "new words", favourite: true))
            .Add(Photos2019 + "theirs.png", SourceKit.Png(21)).Json(Photos2019 + "theirs.png.json", Takeout.Facts("theirs.png", May, 48.5, 11.5, "my own words"))
            .Build());
        await MoveAsync(s, me);
        Assert.Equal("done added=1 present=1 albums=0 nojson=0 failed=0 unsupported=", await Numbers(s, me.Id));
        Assert.Equal(2, await s.Count("select count(*) from assets"));
        // mine stays as it was; theirs is linked, and what my export says about it is not shown to them
        Assert.Equal(1, await s.Count("select count(*) from library_items where person = $1 and asset = $2 and source = 'upload' and caption = '' and not favourite and lat is null", me.Id, mine));
        Assert.Equal(1, await s.Count("select count(*) from library_items where person = $1 and asset = $2 and caption = 'my own words' and lat = 48.5", me.Id, theirs));
        Assert.Equal(1, await s.Count("select count(*) from library_items where person = $1 and asset = $2 and caption = '' and lat is null and import_taken is null", other.Id, theirs));
    }

    [Fact]
    public async Task A_picture_of_a_folder_gets_its_own_copy_and_stays_when_the_folder_goes()
    {
        await using var s = await StartAsync();
        var me = s.Member;
        var bytes = SourceKit.Png(22);
        s.Put("Pictures/old.png", bytes);
        var source = await s.AddAsync("Pictures", me.Id);
        await s.Post($"/sources/{source}/read", s.Admin.Token);
        await s.SettleAsync();
        var picture = await s.AssetAt(source, "old.png");
        s.Put("Export/a.zip", new ZipMaker().Add(Photos2019 + "old.png", bytes).Build());
        await MoveAsync(s, me);
        Assert.Equal("done added=0 present=1 albums=0 nojson=1 failed=0 unsupported=", await Numbers(s, me.Id));

        await s.Post($"/sources/{source}/remove", s.Admin.Token);
        await s.SettleAsync();
        Assert.Equal(bytes, await (await s.Get($"/p/{picture}/original", me.Token)).Content.ReadAsByteArrayAsync());
        Assert.Single(s.TreeFiles());
    }

    [Fact]
    public async Task Another_person_sees_no_move_no_picture_and_no_album()
    {
        await using var s = await StartAsync();
        var me = s.Member;
        var other = await s.Kit.AddPersonAsync("Other", "member");
        PutExport(s);
        await MoveAsync(s, me);
        var run = await s.One<long>("select run_id from imports where person = $1", me.Id);
        var one = await ByName(s, me.Id, "IMG_1.jpg");
        var album = await s.One<Guid>("select id from albums");

        foreach (var path in new[] { $"/p/{one}", $"/p/{one}/tile", $"/p/{one}/original", $"/albums/{album}", $"/api/photos/source-runs/{run}" })
            Assert.Equal(HttpStatusCode.NotFound, (await s.Get(path, other.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Get($"/api/photos/source-runs/{run}?since=0", me.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Get($"/api/photos/source-runs/{run}?since=0", s.Admin.Token)).StatusCode);
        var page = await s.Text("/import", other.Token);
        Assert.DoesNotContain("Der Umzug ist fertig", page);
        Assert.DoesNotContain("broken.jpg", page);
        var read = (await AlbumKit.ToolAsync(s, await AlbumKit.ToolTokenAsync(s, other.Id), "read_import", new { })).Text;
        Assert.DoesNotContain("broken.jpg", read);
        Assert.DoesNotContain("Export", read);
    }

    [Fact]
    public async Task Only_an_administrator_starts_a_move_and_a_member_never_sees_a_folders_name()
    {
        await using var s = await StartAsync();
        var me = s.Member;
        s.Put("Secretfolder/a.zip", new ZipMaker().Add(Photos2019 + "a.jpg", Takeout.Jpeg(30, 20, 10)).Build());
        await LookAsync(s);

        // a member: no form, no look, no start, neither on the page nor through the tool
        var page = await s.Text("/import", me.Token);
        Assert.Contains("takeout.google.com", page);
        Assert.DoesNotContain("Secretfolder", page);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Post("/import", me.Token, ("do", "look"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostStartAsync(s, me.Id, "Secretfolder", me.Token)).StatusCode);
        var token = await AlbumKit.ToolTokenAsync(s, me.Id, "start_import");
        var (ok, _) = await AlbumKit.TryToolAsync(s, token, "start_import", new { folder = "Secretfolder", person = me.Id });
        Assert.False(ok);
        Assert.Equal(0, await s.Count("select count(*) from imports"));
        Assert.DoesNotContain("Secretfolder", (await AlbumKit.ToolAsync(s, token, "read_import", new { })).Text);

        // the administrator sees the folders and starts it for the member, who then follows it without the folder's name
        Assert.Contains("Secretfolder", await s.Text("/import", s.Admin.Token));
        Assert.Contains("Secretfolder", (await AlbumKit.ToolAsync(s, await AlbumKit.ToolTokenAsync(s, s.Admin.Id), "read_import", new { })).Text);
        await MoveAsync(s, me, "Secretfolder");
        Assert.Equal(1, await s.Count("select count(*) from library_items where person = $1", me.Id));
        Assert.Equal(0, await s.Count("select count(*) from library_items where person = $1", s.Admin.Id));
        var done = await s.Text("/import", me.Token);
        Assert.Contains("Der Umzug ist fertig", done);
        Assert.DoesNotContain("Secretfolder", done);
        Assert.DoesNotContain("Secretfolder", (await AlbumKit.ToolAsync(s, token, "read_import", new { })).Text);
        Assert.Contains("Mira", await s.Text("/import", s.Admin.Token));
        Assert.DoesNotContain("Secretfolder", await s.Text("/sources", me.Token));
    }

    [Fact]
    public async Task Likely_duplicates_are_only_recorded_as_pairs()
    {
        await using var s = await StartAsync();
        var large = Takeout.Jpeg(80, 60, 100, "2019:05:04 10:00:00", "Example Cam");
        var small = Takeout.Jpeg(40, 30, 101, "2019:05:04 10:00:00", "Example Cam");       // the same picture made smaller
        var other = Takeout.Jpeg(60, 40, 220, "2019:05:04 10:00:00", "Example Cam");       // another picture of the same second
        var later = Takeout.Jpeg(44, 33, 100, "2019:05:04 10:00:01", "Example Cam");
        s.Put("Export/a.zip", new ZipMaker().Add(Photos2019 + "a.jpg", large).Add(Photos2019 + "b.jpg", small).Add(Photos2019 + "c.jpg", other).Add(Photos2019 + "d.jpg", later).Build());
        await MoveAsync(s, s.Member);
        Assert.Equal(4, await s.Count("select count(*) from library_items"));
        Assert.Equal(1, await s.Count("select count(*) from duplicate_pairs where person = $1", s.Member.Id));
        var a = await ByName(s, s.Member.Id, "a.jpg");
        var b = await ByName(s, s.Member.Id, "b.jpg");
        Assert.Equal(1, await s.Count("select count(*) from duplicate_pairs where (a = $1 and b = $2) or (a = $2 and b = $1)", a, b));
    }

    [Fact]
    public async Task Hostile_and_broken_zips_leave_nothing_outside_and_the_rest_is_taken()
    {
        await using var s = await StartAsync();
        var good = Takeout.Jpeg(30, 20, 10);
        var cut = new ZipMaker().Add(Photos2019 + "cut.jpg", Takeout.Jpeg(31, 20, 20)).Build();
        s.Put("Export/cut.zip", cut[..(cut.Length - 40)]);
        s.Put("Export/hostile.zip", new ZipMaker()
            .Add("../../../../evil.jpg", Takeout.Jpeg(32, 20, 30)).Add("Takeout/Google Photos/../../../up.jpg", Takeout.Jpeg(33, 20, 40)).Add("/abs/root.jpg", Takeout.Jpeg(34, 20, 50))
            .Add(Photos2019 + "bomb.jpg", new byte[30_000_000])
            .Add(Photos2019 + "short.jpg", Takeout.Jpeg(35, 20, 60), sizeSaid: 20)
            .Add(Photos2019 + "long.jpg", Takeout.Jpeg(36, 20, 70), sizeSaid: 5_000_000)
            .Add(Photos2019 + "good.jpg", good)
            .Text(Photos2019 + "good.jpg.json", "{\"title\":\"good.jpg\",\"description\":\"" + new string('x', 2_000_000) + "\"}")       // an endless JSON
            .Build());
        var before = s.Snapshot();
        await MoveAsync(s, s.Member);
        Assert.Equal(before, s.Snapshot());
        Assert.Empty(Directory.GetFiles(s.Kit.DataDir, "*evil*", SearchOption.AllDirectories));
        // names that try to leave are passed over, the bomb and the wrong sizes fail, the cut zip is named
        Assert.Equal("done added=1 present=0 albums=0 nojson=1 failed=4 unsupported=", await Numbers(s, s.Member.Id));
        Assert.Equal(1, await s.Count("select count(*) from assets"));
        Assert.Single(s.TreeFiles());
        Assert.Empty(Directory.GetFiles(s.Inbox.TmpDir));
        Assert.Contains("cut.zip", await s.Text("/import", s.Member.Token));
    }

    [Fact]
    public async Task Without_room_or_drive_the_move_waits_and_goes_on_and_a_part_run_twice_does_nothing_twice()
    {
        await using var s = await StartAsync(TimeSpan.FromMilliseconds(500));
        var me = s.Member;
        PutExport(s);
        s.Disk.Left = Inbox.KeepFree;
        await MoveAsync(s, me);
        Assert.Equal(1, await s.Count("select count(*) from imports where state = 'waiting' and problem = 'room'"));
        Assert.Contains("Der Platz für wartende Bilder ist voll", await s.Text("/import", me.Token));
        Assert.Equal(0, await s.Count("select count(*) from library_items"));
        async Task DueAsync() { await s.Db.ExecuteAsync("update jobs set run_after = now() where kind = 'google' and state = 'waiting'"); await s.SettleAsync(); }

        s.Disk.Left = 1L << 42;
        s.Fs.Hang = true;
        await DueAsync();
        Assert.Equal(1, await s.Count("select count(*) from imports where state = 'waiting' and problem = 'unreachable'"));
        s.Fs.Hang = false;
        await Task.Delay(200);

        // the first part once more, as after a restart that cut it off
        var generation = await s.One<int>("select generation from imports where person = $1", me.Id);
        await s.Kit.App.Services.GetRequiredService<GoogleImporter>().RunAsync(new ImportJob(me.Id, generation, 0), default);
        await DueAsync();
        Assert.Equal("done added=5 present=0 albums=1 nojson=1 failed=1 unsupported=heic:1,mp4:1", await Numbers(s, me.Id));
        Assert.Equal(1, await s.Count("select count(*) from albums"));
        Assert.Equal(5, s.TreeFiles().Length);
    }

    [Fact]
    public async Task A_folder_without_a_zip_or_one_that_is_no_choice_starts_nothing_useful()
    {
        await using var s = await StartAsync();
        s.Put("Export/readme.txt", [1]);
        await MoveAsync(s, s.Member);
        Assert.Equal(1, await s.Count("select count(*) from imports where state = 'failed' and problem = 'no_zips'"));
        Assert.Contains("keine Zip-Datei", await s.Text("/import", s.Member.Token));
        foreach (var folder in new[] { "..", "Export/..", "/etc", "Nothing" }) Assert.False((int)(await PostStartAsync(s, s.Member.Id, folder)).StatusCode is >= 300 and < 400, folder);
        Assert.False((int)(await PostStartAsync(s, Guid.NewGuid())).StatusCode is >= 300 and < 400);
    }
}

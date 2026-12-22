using System.Net;
using Photos.Sources;

namespace Photos.Tests;

/// <summary>
/// Folders read in place (decisions 3 and 4), through the pages and the job: nothing on the drive is ever changed, nothing leaves a source, an empty or silent drive marks nothing, the same bytes are one asset, a hidden picture stays hidden,
/// and a stranger sees neither picture nor source.
/// </summary>
public sealed class SourceTests
{
    private static byte[] Png(int side) => SourceKit.Png(side);

    [Fact]
    public async Task Nothing_below_the_sources_root_is_changed_by_reading_binning_deleting_purging_or_removing()
    {
        await using var s = await SourceKit.StartAsync();
        s.Put("Pictures/one.png", Png(8));
        s.Put("Pictures/2024/two.png", Png(9));
        s.Put("Pictures/2024/three.png", Png(10));
        s.Put("Pictures/clip.heic", [1, 2, 3]);
        s.Put("Pictures/notes.txt", [1]);
        s.Put("Pictures/@eaDir/thumb.png", Png(11));
        var before = s.Snapshot();

        var source = await s.AddAsync("Pictures", s.Member.Id);
        Assert.Equal("ok", await s.ReadAsync(source));
        Assert.Equal(3, await s.Count("select count(*) from library_items where person = $1 and source = 'folder'", s.Member.Id));
        Assert.Equal(2, await s.One<int>("select unsupported from sources where id = $1", source));
        Assert.Equal(6, s.DerivedFiles());

        var one = await s.AssetAt(source, "one.png");
        var two = await s.AssetAt(source, "2024/two.png");
        Assert.Equal(HttpStatusCode.OK, (await s.Get($"/p/{one}/original", s.Member.Token)).StatusCode);
        await s.Post($"/p/{one}/trash", s.Member.Token);
        await s.Post($"/p/{one}/delete", s.Member.Token);
        await s.Post($"/p/{two}/trash", s.Member.Token);
        await s.Db.ExecuteAsync("update library_items set deleted_at = now() - interval '31 days' where asset = $1", two);
        await s.Post("/sources/add", s.Admin.Token, ("do", "look"));
        await s.Db.ExecuteAsync("insert into jobs (kind, key, payload, run_after, created_at, updated_at) values ('purge', 'test', '{}', now(), now(), now())");
        await s.WorkAsync();
        Assert.Equal(before, s.Snapshot());

        await s.Post($"/sources/{source}/remove", s.Admin.Token);
        await s.WorkAsync();
        Assert.Equal(0, await s.Count("select count(*) from sources"));
        Assert.Equal(0, await s.Count("select count(*) from library_items"));
        Assert.Equal(0, await s.Count("select count(*) from assets"));
        Assert.Equal(0, s.DerivedFiles());
        Assert.Equal(before, s.Snapshot());
    }

    [Fact]
    public async Task Symbolic_links_and_dot_dot_never_leave_the_source()
    {
        await using var s = await SourceKit.StartAsync();
        var outside = Path.Combine(s.Kit.DataDir, "outside");
        Directory.CreateDirectory(outside);
        var secret = Path.Combine(outside, "secret.png");
        File.WriteAllBytes(secret, Png(30));
        var real = s.Put("Pictures/real.png", Png(8));
        File.CreateSymbolicLink(Path.Combine(s.Root, "Pictures", "link.png"), secret);
        Directory.CreateSymbolicLink(Path.Combine(s.Root, "Pictures", "linked"), outside);
        Directory.CreateSymbolicLink(Path.Combine(s.Root, "Elsewhere"), outside);

        var source = await s.AddAsync("Pictures", s.Member.Id);
        // a link is no folder to choose, and no name that leaves the root is taken
        Assert.Equal(1, await s.Count("select cardinality(folders) from source_root"));
        foreach (var folder in new[] { "Elsewhere", "..", "../outside", "Pictures/linked" })
        {
            var answer = await s.Post("/sources/add", s.Admin.Token, ("folder", folder), ("person", s.Member.Id.ToString()));
            Assert.False((int)answer.StatusCode is >= 300 and < 400, folder);
        }
        Assert.Equal(1, await s.Count("select count(*) from sources"));

        Assert.Equal("ok", await s.ReadAsync(source));
        Assert.Equal(1, await s.Count("select count(*) from assets"));
        var asset = await s.AssetAt(source, "real.png");
        Assert.Equal(await File.ReadAllBytesAsync(real), await (await s.Get($"/p/{asset}/original", s.Member.Token)).Content.ReadAsByteArrayAsync());

        // a row that was tampered with: the path leaves the source, with the size and time of the file it points at
        var info = new FileInfo(secret);
        foreach (var path in new[] { "../../" + Path.GetFileName(s.Kit.DataDir) + "/outside/secret.png", "linked/secret.png", "link.png" })
        {
            await s.Db.ExecuteAsync("update asset_files set path = $1, bytes = $2, modified = $3", path, info.Length, info.LastWriteTimeUtc.Ticks);
            var refused = await s.Get($"/p/{asset}/original", s.Member.Token);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            Assert.NotEqual(await File.ReadAllBytesAsync(secret), await refused.Content.ReadAsByteArrayAsync());
        }

        // the file swapped for a link after the read
        await s.Db.ExecuteAsync("update asset_files set path = 'real.png'");
        File.Delete(real);
        File.CreateSymbolicLink(real, secret);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Get($"/p/{asset}/original", s.Member.Token)).StatusCode);

        // the source folder swapped for a link
        Directory.Delete(Path.Combine(s.Root, "Pictures"), recursive: true);
        Directory.CreateSymbolicLink(Path.Combine(s.Root, "Pictures"), outside);
        Assert.Equal("unreadable", await s.ReadAsync(source));
        Assert.Equal(1, await s.Count("select count(*) from assets"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await s.Get($"/p/{asset}/original", s.Member.Token)).StatusCode);
    }

    [Fact]
    public async Task An_empty_or_vanished_folder_or_root_marks_nothing_as_missing()
    {
        await using var s = await SourceKit.StartAsync();
        var one = s.Put("Pictures/one.png", Png(8));
        s.Put("Pictures/sub/two.png", Png(9));
        s.Put("Other/x.png", Png(10));
        var source = await s.AddAsync("Pictures", s.Member.Id);
        Assert.Equal("ok", await s.ReadAsync(source));
        var folder = Path.Combine(s.Root, "Pictures");

        async Task Marked(string expected)
        {
            Assert.Equal(expected, await s.ReadAsync(source));
            Assert.Equal(0, await s.Count("select count(*) from asset_files where missing_since is not null"));
            Assert.Equal(2, await s.Count("select count(*) from asset_files where source = $1", source));
        }

        // only empty folders left, then nothing at all, then no folder, then an empty root, then no root
        File.Delete(one);
        File.Delete(Path.Combine(folder, "sub", "two.png"));
        await Marked("empty");
        Directory.Delete(Path.Combine(folder, "sub"));
        await Marked("empty");
        Directory.Delete(folder);
        await Marked("unreachable");
        Directory.Delete(Path.Combine(s.Root, "Other"), recursive: true);
        await Marked("empty");
        Directory.Delete(s.Root);
        await Marked("unreachable");
        Directory.CreateDirectory(s.Root);
    }

    [Fact]
    public async Task A_drive_that_hangs_ends_the_read_marks_nothing_and_takes_no_second_access()
    {
        await using var s = await SourceKit.StartAsync(TimeSpan.FromMilliseconds(400));
        s.Put("Pictures/one.png", Png(8));
        s.Put("Pictures/two.png", Png(9));
        var source = await s.AddAsync("Pictures", s.Member.Id);
        Assert.Equal("ok", await s.ReadAsync(source));
        var asset = await s.AssetAt(source, "one.png");
        File.Delete(Path.Combine(s.Root, "Pictures", "two.png"));

        s.Fs.Hang = true;
        Assert.Equal("unreachable", await s.ReadAsync(source));
        var asked = s.Fs.Calls;
        Assert.Equal("unreachable", await s.ReadAsync(source));
        var download = await s.Get($"/p/{asset}/original", s.Member.Token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, download.StatusCode);
        Assert.Contains($"/p/{asset}/view", await download.Content.ReadAsStringAsync());      // the small copy stays
        Assert.Equal(asked, s.Fs.Calls);                                                     // nothing went to the drive while one access hangs
        Assert.Equal(0, await s.Count("select count(*) from asset_files where missing_since is not null"));

        s.Fs.Hang = false;
        var until = DateTime.UtcNow.AddSeconds(10);
        while (s.Kit.App.Services.GetService(typeof(SourceGate)) is SourceGate { Hung: true } && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.Equal("ok", await s.ReadAsync(source));                                       // half of two: not more than half
        Assert.Equal(1, await s.Count("select count(*) from asset_files where missing_since is not null"));
    }

    [Fact]
    public async Task No_start_and_no_page_view_touches_the_drive()
    {
        await using var s = await SourceKit.StartAsync();
        s.Put("Pictures/one.png", Png(8));
        Assert.Equal(0, s.Fs.Calls);
        var source = await s.AddAsync("Pictures", s.Member.Id);
        await s.ReadAsync(source);
        var asset = await s.AssetAt(source, "one.png");
        var asked = s.Fs.Calls;
        foreach (var file in Directory.GetFiles(Path.Combine(s.Kit.DataDir, "cache"), "*.webp", SearchOption.AllDirectories)) File.Delete(file);
        foreach (var url in new[] { "/", "/sources", "/sources/add", $"/sources/{source}/remove", "/bin", $"/p/{asset}", $"/p/{asset}/tile", $"/p/{asset}/view", "/api/health", "/settings" })
            await s.Get(url, s.Admin.Token);
        foreach (var url in new[] { "/", "/sources", $"/p/{asset}", $"/p/{asset}/tile", $"/p/{asset}/view" }) await s.Get(url, s.Member.Token);
        await s.WorkAsync();
        Assert.Equal(asked, s.Fs.Calls);

        // the next read a person asks for makes the small pictures again
        await s.ReadAsync(source);
        Assert.Equal(2, s.DerivedFiles());
    }

    [Fact]
    public async Task The_same_picture_in_two_sources_and_an_upload_is_one_asset_and_removing_one_place_keeps_the_others()
    {
        await using var s = await SourceKit.StartAsync();
        var same = Png(12);
        var only = Png(13);
        s.Put("Camera/a.png", same);
        s.Put("Camera/only.png", only);
        s.Put("Pictures/copy/b.png", same);
        var camera = await s.AddAsync("Camera", s.Member.Id);
        var pictures = await s.AddAsync("Pictures", s.Member.Id);
        await s.ReadAsync(camera);
        await s.ReadAsync(pictures);
        var asset = await s.AssetAt(camera, "a.png");
        Assert.Equal(asset, await s.AssetAt(pictures, "copy/b.png"));

        var page = await s.Text("/upload", s.Member.Token);
        Assert.Contains("_token", page);
        await Upload(s, s.Member.Token, same);
        await s.WorkAsync();
        Assert.Equal(2, await s.Count("select count(*) from assets"));
        Assert.Equal(2, await s.Count("select count(*) from library_items where person = $1", s.Member.Id));
        Assert.Equal(4, s.DerivedFiles());                                                   // one tile and one viewer copy each
        Assert.Equal(1, await s.Count("select count(*) from assets where id = $1 and path is not null", asset));

        await s.Post($"/sources/{camera}/remove", s.Admin.Token);
        await s.WorkAsync();
        Assert.True(await s.Sees(s.Member.Id, asset));
        Assert.Equal(1, await s.Count("select count(*) from asset_files where asset = $1", asset));
        Assert.Equal(1, await s.Count("select count(*) from assets"));                       // only.png was nowhere else

        await s.Post($"/sources/{pictures}/remove", s.Admin.Token);
        await s.WorkAsync();
        Assert.True(await s.Sees(s.Member.Id, asset));                                        // the upload is the person's own place
        Assert.Equal(same, await (await s.Get($"/p/{asset}/original", s.Member.Token)).Content.ReadAsByteArrayAsync());
    }

    private static async Task Upload(SourceKit s, string session, byte[] bytes)
    {
        var token = System.Text.RegularExpressions.Regex.Match(await s.Text("/upload", session), "name=\"_token\" value=\"([^\"]+)\"").Groups[1].Value;
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        var form = new MultipartFormDataContent { { new StringContent(token), "_token" }, { file, "file", "pic.png" } };
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/photos/upload") { Content = form };
        request.Headers.Add("Cookie", s.Kit.Get("/", session).Headers.GetValues("Cookie").Single());
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        request.Headers.Add("Accept", "application/json");
        Assert.Equal(HttpStatusCode.OK, (await s.Kit.Client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task A_stranger_sees_neither_the_picture_nor_the_source()
    {
        await using var s = await SourceKit.StartAsync();
        s.Put("Holiday-Folder/one.png", Png(8));
        var stranger = await s.Kit.AddPersonAsync("Stranger", "member");
        var source = await s.AddAsync("Holiday-Folder", s.Member.Id);
        await s.ReadAsync(source);
        var asset = await s.AssetAt(source, "one.png");
        var run = await s.One<long>("select run_id from sources where id = $1", source);

        foreach (var url in new[] { $"/p/{asset}", $"/p/{asset}/tile", $"/p/{asset}/view", $"/p/{asset}/original", $"/api/photos/source-runs/{run}" })
        {
            Assert.Equal(HttpStatusCode.OK, (await s.Get(url, s.Member.Token)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await s.Get(url, stranger.Token)).StatusCode);
        }
        Assert.Contains("Holiday-Folder", await s.Text("/sources", s.Member.Token));
        Assert.DoesNotContain("Holiday-Folder", await s.Text("/sources", stranger.Token));
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post($"/sources/{source}/read", stranger.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Post($"/sources/{source}/missing", stranger.Token)).StatusCode);
        // adding and removing are an administrator's, also on one's own source
        foreach (var session in new[] { stranger.Token, s.Member.Token })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await s.Get("/sources/add", session)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await s.Post("/sources/add", session, ("folder", "Holiday-Folder"), ("person", stranger.Id.ToString()))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await s.Post($"/sources/{source}/remove", session)).StatusCode);
        }
        Assert.Equal(1, await s.Count("select count(*) from sources"));
    }

    [Fact]
    public async Task A_hidden_picture_stays_hidden_after_a_new_read()
    {
        await using var s = await SourceKit.StartAsync();
        var one = s.Put("Pictures/one.png", Png(8));
        s.Put("Pictures/two.png", Png(9));
        var source = await s.AddAsync("Pictures", s.Member.Id);
        await s.ReadAsync(source);
        var a = await s.AssetAt(source, "one.png");
        var b = await s.AssetAt(source, "two.png");

        await s.Post($"/p/{a}/trash", s.Member.Token);                 // in the bin
        await s.ReadAsync(source);
        Assert.False(await s.Sees(s.Member.Id, a));
        await s.Post($"/p/{a}/delete", s.Member.Token);                // deleted for good: hidden
        Assert.Equal(1, await s.Count("select count(*) from library_items where asset = $1 and hidden_at is not null", a));
        await s.Post($"/p/{b}/trash", s.Member.Token);
        await s.Db.ExecuteAsync("update library_items set deleted_at = now() - interval '31 days' where asset = $1", b);
        await s.Db.ExecuteAsync("insert into jobs (kind, key, payload, run_after, created_at, updated_at) values ('purge', 'test', '{}', now(), now(), now())");
        await s.WorkAsync();

        File.SetLastWriteTimeUtc(one, DateTime.UtcNow.AddMinutes(-3));      // even a touched file, which is read again
        await s.ReadAsync(source);
        Assert.False(await s.Sees(s.Member.Id, a));
        Assert.False(await s.Sees(s.Member.Id, b));
        Assert.Equal(2, await s.Count("select count(*) from library_items where hidden_at is not null"));
        Assert.DoesNotContain(a.ToString(), await s.Text("/bin", s.Member.Token));
        await s.Post($"/p/{a}/restore", s.Member.Token);
        Assert.False(await s.Sees(s.Member.Id, a));
        Assert.True(File.Exists(one));
    }

    [Fact]
    public async Task A_renamed_file_keeps_its_favourite_and_a_changed_one_is_a_new_picture()
    {
        await using var s = await SourceKit.StartAsync();
        var one = s.Put("Pictures/one.png", Png(8));
        s.Put("Pictures/two.png", Png(9));
        s.Put("Pictures/three.png", Png(10));
        var source = await s.AddAsync("Pictures", s.Member.Id);
        await s.ReadAsync(source);
        var asset = await s.AssetAt(source, "one.png");
        await s.Post($"/p/{asset}/favourite", s.Member.Token, ("on", "1"));

        Directory.CreateDirectory(Path.Combine(s.Root, "Pictures", "2025"));
        File.Move(one, Path.Combine(s.Root, "Pictures", "2025", "renamed.png"));
        Assert.Equal("ok", await s.ReadAsync(source));
        Assert.Equal(asset, await s.AssetAt(source, "2025/renamed.png"));
        Assert.Equal(1, await s.Count("select count(*) from asset_files where asset = $1", asset));
        Assert.Equal(1, await s.Count("select count(*) from library_items where asset = $1 and favourite", asset));
        Assert.Equal(3, await s.Count("select count(*) from library_items"));

        // other bytes under the same name: the old picture keeps its small copy and says that the original is missing
        var two = await s.AssetAt(source, "two.png");
        File.WriteAllBytes(Path.Combine(s.Root, "Pictures", "two.png"), Png(20));
        Assert.Equal("ok", await s.ReadAsync(source));
        Assert.NotEqual(two, await s.AssetAt(source, "two.png"));
        Assert.True(await s.Sees(s.Member.Id, two));
        Assert.Equal(1, await s.Count("select count(*) from asset_files where asset = $1 and missing_since is not null", two));
        var viewer = await s.Text($"/p/{two}", s.Member.Token);
        Assert.DoesNotContain($"/p/{two}/original", viewer);                     // no download of what is not there
        Assert.Contains("notice warn", viewer);                                   // and the word that says so
        Assert.Equal(HttpStatusCode.OK, (await s.Get($"/p/{two}/view", s.Member.Token)).StatusCode);
    }

    [Fact]
    public async Task More_than_half_missing_needs_a_persons_yes()
    {
        await using var s = await SourceKit.StartAsync();
        var files = Enumerable.Range(8, 5).Select(i => s.Put($"Pictures/{i}.png", Png(i))).ToList();
        var source = await s.AddAsync("Pictures", s.Member.Id);
        await s.ReadAsync(source);
        var asset = await s.AssetAt(source, "8.png");
        var bytes = File.ReadAllBytes(files[0]);
        var time = File.GetLastWriteTimeUtc(files[0]);
        foreach (var f in files.Take(3)) File.Delete(f);

        Assert.Equal("confirm", await s.ReadAsync(source));
        Assert.Equal(0, await s.Count("select count(*) from asset_files where missing_since is not null"));
        Assert.Equal(3, await s.One<int>("select pending_missing from sources where id = $1", source));
        Assert.Contains($"/sources/{source}/missing", await s.Text("/sources", s.Member.Token));
        // "read now" is not the yes, also when many other files appeared meanwhile (a wrong drive): half stays half of what was there before the question
        var others = Enumerable.Range(30, 9).Select(i => s.Put($"Pictures/{i}.png", Png(i))).ToList();
        Assert.Equal("confirm", await s.ReadAsync(source));
        Assert.Equal("confirm", await s.ReadAsync(source));
        Assert.Equal(0, await s.Count("select count(*) from asset_files where missing_since is not null"));

        await s.Post($"/sources/{source}/missing", s.Member.Token);
        await s.WorkAsync();
        Assert.Equal("ok", await s.State(source));
        Assert.Equal(3, await s.Count("select count(*) from asset_files where missing_since is not null"));
        Assert.Equal(3, await s.One<int>("select missing from sources where id = $1", source));
        Assert.True(await s.Sees(s.Member.Id, asset));

        File.WriteAllBytes(files[0], bytes);
        File.SetLastWriteTimeUtc(files[0], time);
        await s.ReadAsync(source);
        Assert.Equal(2, await s.Count("select count(*) from asset_files where missing_since is not null"));
        Assert.Equal(0, await s.One<int>("select asked from sources where id = $1", source));
    }
}
